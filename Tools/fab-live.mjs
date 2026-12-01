import { spawn } from 'node:child_process';
import { consumeHistory } from './fab-kafka.mjs';
import { createHash, randomUUID } from 'node:crypto';
import { createReadStream, existsSync } from 'node:fs';
import { mkdir, mkdtemp, open, readFile, stat, writeFile } from 'node:fs/promises';
import http from 'node:http';
import { createRequire } from 'node:module';
import { tmpdir } from 'node:os';
import { delimiter, extname, isAbsolute, join, relative, resolve } from 'node:path';
import { createInterface } from 'node:readline';
import { fileURLToPath, pathToFileURL } from 'node:url';
import { setTimeout as delay } from 'node:timers/promises';

const args = new Map();
for (let i = 2; i < process.argv.length; i += 2) {
    if (!process.argv[i].startsWith('--') || !process.argv[i + 1])
        throw Error('Pass arguments as --option value.');
    args.set(process.argv[i], process.argv[i + 1]);
}
if (!args.has('--observatory'))
    throw Error('Pass --observatory <oht-observatory-v04-fixed/oht-observatory>.');

const observatory = resolve(args.get('--observatory'));
const project = resolve(args.get('--project') ?? fileURLToPath(new URL('..', import.meta.url)));
const webRoot = args.has('--web-root') ? resolve(args.get('--web-root')) : null;
const rate = Number(args.get('--rate') ?? 1);
const port = Number(args.get('--port') ?? 8788);
const openBrowser = args.get('--open-browser') === '1';
const kafka = args.get('--kafka-broker');
const historyId = args.get('--history-id');
const teamPath = '/api/oht-3d/v1/live';
const bind = args.get('--bind') ?? '127.0.0.1';
if (kafka && (!historyId || !args.has('--topology')))
    throw Error('Kafka mode needs --history-id and --topology from the team input.');
if (!kafka && (historyId || bind !== '127.0.0.1'))
    throw Error('The standalone simulator only listens on loopback.');
if (kafka && openBrowser) throw Error('Open the team web application to use Kafka mode.');
if (openBrowser && !webRoot) throw Error('Set --web-root when opening the demo browser.');
if (![1, 60].includes(rate)) throw Error('Use a wall-clock rate of 1x or 60x.');
if (!Number.isInteger(port) || port < 1 || port > 65535) throw Error('Invalid listen port.');

const loadJson = async path => JSON.parse(await readFile(path, 'utf8'));
const resources = join(project, 'Assets/OHTFab/Resources/OHTFab');
const [layout, provenance, config] = await Promise.all([
    loadJson(join(resources, 'fab_layout.json')),
    loadJson(join(resources, 'source_validation.json')),
    kafka ? null : loadJson(join(observatory, 'scripts/simulator-config.json'))
]);
const simulator = join(observatory, 'vendor/simulator');
if (!kafka) {
    const commit = (await readFile(join(simulator, 'UPSTREAM_COMMIT.txt'), 'utf8')).trim();
    if (commit !== layout.sourceCommit || config.output.run_id !== layout.runId)
        throw Error('The bundled simulator configuration does not match this Unity FAB.');
    for (const key of Object.keys(config.inputs))
        config.inputs[key] = resolve(observatory, 'scripts', config.inputs[key]);
}

const artifact = await loadJson(kafka ? resolve(args.get('--topology')) : config.inputs.topology_path);
const topology = artifact.model;
const topologySha = artifact.validation.content_sha256;
function canonicalJson(value) {
    if (Array.isArray(value)) return '[' + value.map(canonicalJson).join(',') + ']';
    if (value && typeof value === 'object')
        return '{' + Object.keys(value).sort().map(key => JSON.stringify(key) + ':' + canonicalJson(value[key])).join(',') + '}';
    return JSON.stringify(value);
}
const topologyContent = { schema_version: artifact.schema_version, model: topology, provenance: artifact.provenance };
if (createHash('sha256').update(canonicalJson(topologyContent)).digest('hex') !== topologySha)
    throw Error('Topology content does not match its declared SHA-256.');
const layoutBytes = await readFile(join(resources, 'fab_layout.json'));
const layoutSha = createHash('sha256').update(layoutBytes).digest('hex');
if (layout.runId !== provenance.sourceRunId || !/^[0-9a-f]{64}$/.test(topologySha))
    throw Error('Missing topology or run provenance.');
const railIndex = new Map(layout.rails.map((rail, index) => [rail.id, index]));
const rawRails = new Map(topology.rails.map(rail => [rail.id, rail]));
const rawNodes = new Map(topology.nodes.map(node => [node.id, node]));
const rawEquipment = new Map(topology.equipment.map(asset => [asset.id, asset]));
const rawVehicles = new Map(topology.vehicles.map(vehicle => [vehicle.id, vehicle]));
const near = (a, b) => Math.abs(a - b) < 1e-5;
const samePosition = (entry, raw) => raw && near(entry.x, raw.x_um / 1e6 - layout.centerX)
    && near(entry.z, -raw.y_um / 1e6 - layout.centerZ);
if (topology.rails.length !== layout.rails.length || topology.nodes.length !== layout.nodes.length ||
    topology.equipment.length !== layout.equipment.length || topology.vehicles.length !== layout.vehicles.length ||
    !layout.nodes.every(node => samePosition(node, rawNodes.get(node.id))) ||
    !layout.equipment.every(asset => {
        const raw = rawEquipment.get(asset.id);
        return samePosition(asset, raw) && near(asset.w, raw.width_um / 1e6) && near(asset.d, raw.height_um / 1e6);
    }) ||
    !layout.rails.every(rail => {
        const raw = rawRails.get(rail.id);
        return raw && raw.from_node === layout.nodes[rail.a].id && raw.to_node === layout.nodes[rail.b].id &&
            raw.length_um === rail.lengthUm;
    }) ||
    !layout.vehicles.every(vehicle => {
        const raw = rawVehicles.get(vehicle.id);
        return raw && railIndex.get(raw.rail_id) === vehicle.rail && raw.offset_um === vehicle.offsetUm;
    })) throw Error('Simulator topology does not match the Unity FAB.');

const bundledEngine = join(observatory, 'live.mjs');
let observatoryModule;
if (kafka && existsSync(bundledEngine)) {
    observatoryModule = await import(pathToFileURL(bundledEngine).href);
} else {
    const requireFromObservatory = createRequire(join(observatory, 'package.json'));
    const { tsImport } = await import(pathToFileURL(requireFromObservatory.resolve('tsx/esm/api')).href);
    observatoryModule = await tsImport(pathToFileURL(join(observatory, 'src/live.ts')).href, import.meta.url);
}
const { LiveEngine, STREAM_PROTOCOL } = observatoryModule;
// Carry the baseline frame at the start of each bounded live window.
const historyUs = (rate === 1 ? 8 : 12) * 1e6 * rate;
function createEngine(runId) {
    const instance = new LiveEngine({
        protocol: STREAM_PROTOCOL, topology, runId, startSequence: 1, source: kafka ? 'team-kafka' : 'running-simulator'
    });
    const compact = instance.replay.compact.bind(instance.replay);
    instance.replay.compact = now => compact(now - (historyUs - 8e6), 4096);
    return instance;
}
let engine = kafka ? null : createEngine(layout.runId);

class JsonLines {
    constructor(path) {
        this.path = path;
        this.offset = 0;
        this.pending = '';
        this.lines = [];
        this.decoder = new TextDecoder('utf-8', { fatal: true });
        this.buffer = Buffer.alloc(64 * 1024);
    }

    async read() {
        this.file ??= await open(this.path, 'r');
        let bytesRead;
        do {
            ({ bytesRead } = await this.file.read(this.buffer, 0, this.buffer.length, this.offset));
            this.offset += bytesRead;
            this.pending += this.decoder.decode(this.buffer.subarray(0, bytesRead), { stream: true });
            const lines = this.pending.split('\n');
            this.pending = lines.pop();
            if (this.pending.length > 65_536) throw Error('Oversized or incomplete simulator record.');
            for (const line of lines) {
                if (line.trim()) this.lines.push(JSON.parse(line));
            }
        } while (bytesRead === this.buffer.length);
    }

    async close() { await this.file?.close(); }
}

const session = randomUUID();
const localHorizonUs = config?.execution.horizon_us;
const maxWindowBytes = 8 * 1024 * 1024;
const maintenanceTypes = new Set(['maintenance_pending', 'maintenance_started', 'maintenance_recovered']);
const maintenanceBaseline = new Map();
const recoveryBaseline = new Map();
const poseObservedAt = new Map();
let maintenance = [];
let completionTimes = [];
let sourceMode;
let startUs = 0;
let observedJoin = false;
let lastPublication = 0;
let publishTimer;
let recent = [];
let published;
let child;
let started = false;
let failure;
let eventsBeforeWindow = 0;

function normalizeEvent(event) {
    const p = event.payload;
    const refs = event.entity_refs;
    return {
        timeUs: event.simulation_time_us, sequence: event.event_sequence, type: event.event_type, eventId: event.event_id,
        target: p.vehicle_id ?? p.tool_id ?? refs.equipment_ids?.[0] ?? refs.oht_ids?.[0] ?? p.target_id ?? '',
        lot: p.lot_id ?? '', transfer: p.transfer_id ?? '', kind: p.kind ?? ''
    };
}

function normalizeFrame(frame, vehicleId) {
    const poseUnavailable = observedJoin && frame.time < (poseObservedAt.get(vehicleId) ?? Infinity);
    const m = poseUnavailable ? null : frame.motion;
    return {
        timeUs: frame.time, sequence: frame.sequence, rail: railIndex.get(frame.pose.rail_id), offsetUm: frame.pose.offset_um,
        status: frame.status, task: frame.task ?? '', transfer: frame.transfer ?? '', lot: frame.lot ?? '',
        carrier: frame.carrier ?? '', port: frame.port ?? '', faultCount: frame.faults.length,
        infrastructureFaultCount: frame.infrastructureFaults?.length ?? 0,
        ...(poseUnavailable ? { poseUnavailable: true } : {}),
        ...(m ? { motion: {
            startUs: m.start, endUs: m.end, progress0: m.progress0, paused: m.paused,
            parts: m.parts.map(p => ({ rail: railIndex.get(p.rail_id), low: p.low, high: p.high, seconds: p.seconds }))
        } } : {})
    };
}

function publish(ended) {
    const windowStartUs = Math.max(startUs, engine.time - historyUs);
    const firstRetained = recent.findIndex(e => e.timeUs >= windowStartUs);
    const trim = Math.max(firstRetained < 0 ? recent.length : firstRetained, kafka ? recent.length - 4096 : 0);
    eventsBeforeWindow += trim;
    recent = recent.slice(trim);

    if (kafka) {
        let consumed = 0;
        for (const record of maintenance) {
            if (record.timeUs >= windowStartUs) break;
            const key = JSON.stringify([record.id, record.causeId]);
            if (record.type === 'maintenance_recovered') {
                maintenanceBaseline.delete(key);
                recoveryBaseline.set(record.id, record);
            } else maintenanceBaseline.set(key, record);
            consumed++;
        }
        maintenance = maintenance.slice(consumed);
    }

    const tracks = layout.vehicles.map(vehicle => {
        const frames = engine.replay.frames.get(vehicle.id);
        const first = frames.findIndex(frame => frame.time >= windowStartUs);
        const index = first < 0 ? frames.length - 1 : Math.max(0, first - 1);
        if (frames[index].time > windowStartUs) throw Error('The live window lost its track baseline.');
        return { id: vehicle.id, frames: frames.slice(index).map(frame => normalizeFrame(frame, vehicle.id)) };
    });
    const runId = engine.hello.runId;
    const horizonUs = localHorizonUs ?? Math.max(1e6, engine.time);
    const recentMaintenance = kafka ? [...maintenanceBaseline.values(), ...recoveryBaseline.values(), ...maintenance]
        .sort((a, b) => a.timeUs - b.timeUs) : maintenance;
    const body = JSON.stringify({
        version: 1, session, topologySha, layoutSha, runId, rate, historyId, sourceMode, startUs,
        frontierUs: engine.time, windowStartUs, horizonUs, sequence: engine.sequence,
        eventsBeforeWindow, ended, tracks,
        eventData: { runId, durationSeconds: horizonUs / 1e6, events: recent, maintenance: recentMaintenance, completionTimes }
    });
    if (kafka && Buffer.byteLength(body) > maxWindowBytes)
        throw Error('The confirmed live window is larger than 8 MiB. Use a lower publication pace or a smaller review slice.');
    published = body;
    lastPublication = performance.now();
}

function ingestCommitted(records) {
    for (let i = 0; i < records.length; i += 128) {
        const batch = records.slice(i, i + 128);
        for (const event of batch) {
            const p = event.payload;
            if (p?.tool_id && !rawEquipment.has(p.tool_id))
                throw Error('Simulator event references a tool absent from this topology.');
            if (maintenanceTypes.has(event.event_type)) {
                if (!rawEquipment.has(p?.tool_id) || typeof p?.id !== 'string' || !p.id ||
                    !['pm', 'breakdown', 'injected'].includes(p.kind))
                    throw Error('Incompatible maintenance event. Check the published simulator schema.');
                maintenance.push({ id: p.tool_id, type: event.event_type, timeUs: event.simulation_time_us,
                    kind: p.kind, causeId: p.id, eventId: event.event_id });
            }
            if (observedJoin && p?.vehicle_id && (event.event_type.startsWith('oht_') || event.event_type.startsWith('transfer_')) &&
                (p.pose || event.event_type === 'oht_segment') &&
                !poseObservedAt.has(p.vehicle_id))
                poseObservedAt.set(p.vehicle_id, event.simulation_time_us);
            if (!kafka && event.event_type === 'transfer_delivered') completionTimes.push(event.simulation_time_us);
            recent.push(normalizeEvent(event));
        }
        engine.ingest(batch, batch.at(-1).simulation_time_us);
        if (engine.replay.unresolved > 0) throw Error('Unresolved directed rail path in simulator output.');
    }
}

function showFailure(error) {
    failure = error.message;
    clearTimeout(publishTimer);
    if (child && child.exitCode === null) child.kill();
    console.error('[FAB LIVE] ' + failure);
}

function publishKafkaWindow(ended) {
    clearTimeout(publishTimer);
    const wait = lastPublication + 250 - performance.now();
    if (ended || !published || wait <= 0) publish(ended);
    else publishTimer = setTimeout(() => {
        try { if (!failure) publish(false); }
        catch (error) { showFailure(error); }
    }, wait);
}

function startKafka() {
    return consumeHistory({ bootstrap: kafka, historyId, topologySha, topic: args.get('--topic') ?? 'fab.source.v1',
        python: args.get('--python') ?? 'python' }, {
        child: proc => { child = proc; },
        frontier(declaration, records, frontierUs, ended) {
            if (!engine) {
                if (!records.length) return;
                engine = createEngine(declaration.source_run_id);
                engine.sequence = declaration.base_sequence;
                sourceMode = declaration.source_mode;
                observedJoin = declaration.base_sequence > 0 || declaration.startup_context?.kind !== 'run_start';
                if (observedJoin) {
                    startUs = records[0].simulation_time_us;
                    if (declaration.base_sequence === 0 && startUs !== 0)
                        throw Error('An initial source sequence requires the simulation start context.');
                    engine.time = startUs;
                    eventsBeforeWindow = declaration.base_sequence;
                    for (const frames of engine.replay.frames.values()) {
                        const frame = frames[0];
                        frame.status = 'unknown';
                        frame.carrier = null;
                        frame.time = startUs;
                        frame.sequence = declaration.base_sequence;
                    }
                }
            }
            ingestCommitted(records);
            if (frontierUs !== engine.time) throw Error('The Kafka event frontier is inconsistent.');
            // Keep raw projection and response history bounded even during a catch-up burst.
            if (recent.length > 4096) {
                const extra = recent.length - 4096;
                eventsBeforeWindow += extra;
                recent = recent.slice(extra);
            }
            publishKafkaWindow(ended);
        }
    });
}

async function startSimulation() {
    const scratchParent = args.has('--runs') ? resolve(args.get('--runs')) : tmpdir();
    await mkdir(scratchParent, { recursive: true });
    const scratch = await mkdtemp(join(scratchParent, 'oht-live-'));
    const run = join(scratch, 'output');
    config.output.directory = run;
    config.replay.rate = rate;
    const configPath = join(scratch, 'config.json');
    await writeFile(configPath, JSON.stringify(config));
    const pythonPath = [join(simulator, 'src'), process.env.PYTHONPATH].filter(Boolean).join(delimiter);
    child = spawn(args.get('--python') ?? 'python', [
        '-B', fileURLToPath(new URL('./fab-simulator.py', import.meta.url)), 'run', '--config', configPath,
        '--progress', '--progress-interval', '0.2'
    ], { env: { ...process.env, PYTHONPATH: pythonPath }, windowsHide: true });
    console.log('[FAB LIVE] Starting new simulator process for ' + layout.runId + ' at ' + rate + 'x: ' + run);

    let exited = false;
    let exitCode;
    let progressUs = 0;
    let summary;
    let diagnostics = '';
    child.on('error', error => { diagnostics = error.message; exited = true; });
    child.on('close', code => { exitCode = code; exited = true; });
    createInterface({ input: child.stderr }).on('line', line => {
        try {
            const report = JSON.parse(line);
            const isFrontier = report.schema === 'fab-progress-v1' || report.schema === 'fab-live-frontier-v1';
            if (isFrontier && Number.isSafeInteger(report.now_us) && report.now_us >= 0 && report.now_us <= localHorizonUs)
                progressUs = Math.max(progressUs, report.now_us);
        } catch {
            diagnostics = line.slice(0, 1000);
        }
    });
    createInterface({ input: child.stdout }).on('line', line => {
        try { summary = JSON.parse(line); }
        catch { diagnostics = line.slice(0, 1000); }
    });

    const inputs = ['events.jsonl', 'oht.jsonl'].map(file => new JsonLines(join(run, file)));
    try {
        const deadline = Date.now() + 90_000;
        while (!await Promise.all(inputs.map(input => stat(input.path).then(() => true, () => false))).then(x => x.every(Boolean))) {
            if (exited || Date.now() > deadline) throw Error('Simulator outputs did not open. ' + (summary?.error ?? diagnostics));
            await delay(100);
        }

        while (true) {
            const observedUs = progressUs;
            const done = exited;
            await Promise.all(inputs.map(input => input.read()));
            const committed = [];
            while (true) {
                const heads = inputs.filter(input => input.lines.length);
                if (!heads.length) break;
                const next = heads.reduce((a, b) => a.lines[0].event_sequence < b.lines[0].event_sequence ? a : b);
                if (next.lines[0].event_sequence !== engine.sequence + committed.length + 1) break;
                committed.push(next.lines.shift());
            }

            const changed = committed.length > 0;
            ingestCommitted(committed);

            const missing = inputs.some(input => input.lines.length);
            if (done && (exitCode !== 0 || missing || summary?.last_committed_sequence !== engine.sequence))
                throw Error('Simulator stopped before its committed frontier. ' + (summary?.error ?? diagnostics));
            const frontierUs = missing ? engine.time : Math.max(engine.time, done ? summary.now_us : observedUs);
            const advanced = frontierUs > engine.time;
            if (advanced) engine.ingest([], frontierUs);
            if (engine.sequence && (changed || advanced || done)) publish(done);
            if (done) {
                console.log('[FAB LIVE] Ended at sequence ' + engine.sequence + ', delivered ' + engine.completed);
                return;
            }
            await delay(120);
        }
    } finally {
        await Promise.all(inputs.map(input => input.close()));
    }
}

const mime = new Map([
    ['.html', 'text/html; charset=utf-8'], ['.js', 'text/javascript; charset=utf-8'],
    ['.wasm', 'application/wasm'], ['.data', 'application/octet-stream'], ['.json', 'application/json'],
    ['.css', 'text/css; charset=utf-8'], ['.png', 'image/png'], ['.ico', 'image/x-icon']
]);
function json(response, status, body) {
    response.writeHead(status, {
        'Content-Type': 'application/json; charset=utf-8', 'Content-Length': Buffer.byteLength(body), 'Cache-Control': 'no-store'
    });
    response.end(body);
}

const server = http.createServer(async (request, response) => {
    try {
        const url = new URL(request.url, 'http://localhost');
        const path = decodeURIComponent(url.pathname);
        if (request.method !== 'GET' && request.method !== 'HEAD') {
            response.writeHead(405).end();
            return;
        }
        if (path === '/healthz') {
            json(response, 200, JSON.stringify({ service: 'oht-live', mode: kafka ? 'kafka' : 'local' }));
            return;
        }
        if (path === teamPath) {
            if (!kafka || url.searchParams.get('history_id') !== historyId)
                json(response, 404, '{"state":"history_unavailable"}');
            else if (failure) json(response, 503, '{"state":"source_error"}');
            else if (published) json(response, 200, published);
            else json(response, 202, '{"state":"waiting_for_kafka_history"}');
            return;
        }
        if (!kafka && path === '/oht-live') {
            if (!started && request.method === 'GET') {
                started = true;
                startSimulation().catch(showFailure);
            }
            if (failure) json(response, 503, JSON.stringify({ state: 'error', message: failure }));
            else if (published) json(response, 200, published);
            else json(response, 202, '{"state":"starting"}');
            return;
        }
        if (!webRoot) { response.writeHead(404).end(); return; }
        const file = resolve(webRoot, '.' + (path === '/' ? '/index.html' : path));
        const subpath = relative(webRoot, file);
        if (!subpath || subpath.startsWith('..') || isAbsolute(subpath)) {
            response.writeHead(404).end();
            return;
        }
        const info = await stat(file).catch(() => null);
        if (!info?.isFile()) { response.writeHead(404).end(); return; }
        response.writeHead(200, {
            'Content-Type': mime.get(extname(file)) ?? 'application/octet-stream',
            'Content-Length': info.size, 'Cache-Control': 'no-store'
        });
        if (request.method === 'HEAD') response.end();
        else createReadStream(file).on('error', error => response.destroy(error)).pipe(response);
    } catch (error) {
        if (response.headersSent) response.destroy(error);
        else response.writeHead(400).end();
    }
});
const serverUrl = new URL(`http://127.0.0.1:${port}/`);

function openDemoInBrowser() {
    const opener = spawn('powershell.exe', [
        '-NoProfile', '-NonInteractive', '-Command', `Start-Process '${serverUrl.href}'`
    ], { stdio: 'ignore', windowsHide: true });
    const showAddress = () => console.log('[FAB LIVE] Open ' + serverUrl.href + ' in your browser.');
    opener.once('error', showAddress);
    opener.once('exit', code => { if (code !== 0) showAddress(); });
}

async function isDemoAlreadyRunning() {
    try {
        const request = { signal: AbortSignal.timeout(2500), redirect: 'error' };
        const [page, live] = await Promise.all([
            fetch(serverUrl, request),
            fetch(new URL('oht-live', serverUrl), { ...request, method: 'HEAD' })
        ]);
        return page.ok && [200, 202, 503].includes(live.status) &&
            live.headers.get('content-type')?.includes('application/json') &&
            (await page.text()).includes('id="unity-canvas"');
    } catch {
        return false;
    }
}

if (openBrowser) {
    server.on('error', async error => {
        if (error.code === 'EADDRINUSE' && await isDemoAlreadyRunning()) {
            console.log('[FAB LIVE] Reusing the server at ' + serverUrl.href);
            openDemoInBrowser();
            return;
        }
        console.error('[FAB LIVE] Unable to start the server: ' + error.message);
        process.exitCode = 1;
    });
}
server.listen(port, bind, () => {
    console.log('[FAB LIVE] ' + (webRoot ? serverUrl.href : new URL(kafka ? teamPath : 'oht-live', serverUrl).href));
    if (kafka) startKafka().catch(showFailure);
    if (openBrowser) {
        console.log('[FAB LIVE] Keep this window open. Press Ctrl+C to stop the server.');
        openDemoInBrowser();
    }
});
function stop() {
    clearTimeout(publishTimer);
    if (child && child.exitCode === null) child.kill();
    server.closeAllConnections();
    server.close();
}
process.on('SIGINT', stop);
process.on('SIGTERM', stop);
