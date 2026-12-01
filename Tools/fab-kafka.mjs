import { spawn } from 'node:child_process';
import { createHash } from 'node:crypto';
import { createInterface } from 'node:readline';
import { fileURLToPath } from 'node:url';

const SOURCE_EVENT_KEY = ',"source_event":';
const WINDOW_RECORD_LIMIT = 16_384;
const safeInteger = value => Number.isSafeInteger(value) && value >= 0;
const text = value => typeof value === 'string' && value.length > 0;

function unpack(line, envelope) {
    const key = line.indexOf(SOURCE_EVENT_KEY);
    if (key < 0 || !line.endsWith('}')) throw Error('Missing exact original source bytes.');
    const body = line.slice(key + SOURCE_EVENT_KEY.length, -1);
    const raw = Buffer.from(body + '\n');
    const sha = createHash('sha256').update(raw).digest('hex');
    const original = envelope.source_event;
    if (envelope.record_sha256 !== sha || raw.length !== envelope.byte_length ||
        !['events', 'oht'].includes(envelope.source_stream) ||
        !safeInteger(envelope.byte_offset) || !text(envelope.source_file) ||
        !original || original.schema_version !== 'fab-events-v3' ||
        original.run_id !== envelope.source_run_id || original.event_id !== envelope.event_id ||
        original.event_sequence !== envelope.event_sequence || original.event_type !== envelope.event_type ||
        original.simulation_time_us !== envelope.simulation_time_us || !safeInteger(original.event_sequence) ||
        !safeInteger(original.simulation_time_us))
        throw Error('Kafka source envelope disagrees with the original event.');
    return original;
}

export async function consumeHistory(options, hooks) {
    const child = spawn(options.python, ['-B', '-u', fileURLToPath(new URL('./fab-kafka.py', import.meta.url)),
        options.bootstrap, options.topic, options.historyId], { windowsHide: true, stdio: ['ignore', 'pipe', 'pipe'] });
    hooks.child(child);
    let diagnostics = '';
    child.stderr.setEncoding('utf8').on('data', chunk => { diagnostics = (diagnostics + chunk).slice(-1600); });
    const exited = new Promise((resolve, reject) => {
        child.once('error', reject);
        child.once('close', resolve);
    });
    exited.catch(() => {});

    let declaration;
    let lastSequence;
    let lastTime = 0;
    let complete = false;
    let pending = [];
    const recentHashes = new Map();
    const decoder = new TextDecoder("utf-8", { fatal: true });
    try {
        for await (const packet of createInterface({ input: child.stdout, crlfDelay: Infinity })) {
            const line = decoder.decode(Buffer.from(packet, 'base64'));
            const record = JSON.parse(line);
            if (record.envelope_version !== 'fab-ingest-envelope-v1' || record.history_id !== options.historyId)
                throw Error('Kafka envelope version or history ID mismatch.');
            if (record.record_kind === 'attempt_declared') {
                if (record.coverage_kind !== 'contiguous' || record.event_schema !== 'fab-events-v3' ||
                    record.topology_id !== options.topologySha || !safeInteger(record.base_sequence) ||
                    !text(record.attempt_id) || !text(record.source_run_id) ||
                    !['recorded', 'simulated_live'].includes(record.source_mode))
                    throw Error('Kafka attempt is not compatible with this viewer topology and coverage.');
                const identity = JSON.stringify([record.attempt_id, record.attempt_ordinal, record.parent_attempt_id,
                    record.source_run_id, record.source_mode, record.base_sequence, record.accepted_through_sequence,
                    record.startup_context?.kind]);
                if (declaration && declaration.identity !== identity)
                    throw Error('This viewer requires one authoritative attempt per Kafka history. Use a distinct history for a comparison run.');
                declaration ??= { record, identity };
                lastSequence ??= record.base_sequence;
                continue;
            }
            if (!declaration || record.attempt_id !== declaration.record.attempt_id)
                throw Error('The Kafka attempt declaration is missing. Check retention and the chosen history ID.');

            if (record.record_kind === 'source_event') {
                const event = unpack(line, record);
                if (event.run_id !== declaration.record.source_run_id) throw Error('Kafka source run changed.');
                const sequence = event.event_sequence;
                if (typeof record.within_accepted_bounds !== 'boolean')
                    throw Error('Kafka event does not declare whether its sequence is authoritative.');
                const limit = declaration.record.accepted_through_sequence;
                const accepted = sequence > declaration.record.base_sequence && (limit == null || sequence <= limit);
                if (record.within_accepted_bounds !== accepted) throw Error('Kafka event disagrees with attempt sequence bounds.');
                if (!accepted) continue;
                if (sequence <= lastSequence) {
                    if (recentHashes.has(sequence) && recentHashes.get(sequence) !== record.record_sha256)
                        throw Error('Duplicate Kafka sequence has different source bytes.');
                    continue;
                }
                if (complete || sequence !== lastSequence + 1 || event.simulation_time_us < lastTime)
                    throw Error('Kafka source sequence has a gap or moved backwards.');
                if (pending.length >= WINDOW_RECORD_LIMIT) throw Error('Too many Kafka events without a source frontier.');
                lastSequence = sequence;
                lastTime = event.simulation_time_us;
                recentHashes.set(sequence, record.record_sha256);
                if (recentHashes.size > WINDOW_RECORD_LIMIT) recentHashes.delete(recentHashes.keys().next().value);
                pending.push(event);
                continue;
            }

            if (record.record_kind !== 'source_frontier' || !safeInteger(record.frontier_sequence) ||
                typeof record.complete !== 'boolean')
                throw Error('Unrecognized Kafka record or invalid source frontier.');
            if (record.frontier_sequence < lastSequence) continue;
            if (record.frontier_sequence > lastSequence) throw Error('Kafka frontier has events the viewer has not received.');
            if (pending.length || (record.complete && !complete))
                hooks.frontier(declaration.record, pending, lastTime, record.complete);
            pending = [];
            complete ||= record.complete;
        }
        const code = await exited;
        throw Error(diagnostics.trim() || 'Kafka reader exited (' + code + ').');
    } finally {
        if (child.exitCode === null) child.kill();
    }
}