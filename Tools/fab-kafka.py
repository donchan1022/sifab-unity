"""Read one FAB history without publishing or advancing any Kafka group."""
import base64
import json
import os
from pathlib import Path
import sys
from uuid import uuid4

from confluent_kafka import Consumer, KafkaError, TopicPartition


def read_history(bootstrap, topic, history_id):
    options = {}
    if path := os.environ.get("OHT_KAFKA_CONFIG_FILE"):
        options = json.loads(Path(path).read_text(encoding="utf-8"))
        if any(key != "security.protocol" and not key.startswith(("sasl.", "ssl.")) for key in options):
            raise ValueError("Only Kafka transport security settings belong in OHT_KAFKA_CONFIG_FILE.")

    reader = Consumer({
        **options,
        "bootstrap.servers": bootstrap,
        "group.id": f"oht-3d-readonly-{uuid4()}",
        "enable.auto.commit": False,
        "enable.auto.offset.store": False,
        "allow.auto.create.topics": False,
        "auto.offset.reset": "error",
        "isolation.level": "read_committed",
    })
    try:
        metadata = reader.list_topics(topic, timeout=15).topics.get(topic)
        if not metadata or metadata.error or not metadata.partitions:
            raise ValueError("The FAB source topic is unavailable.")
        assignments = []
        for partition in metadata.partitions:
            item = TopicPartition(topic, partition)
            low, _ = reader.get_watermark_offsets(item, timeout=10)
            assignments.append(TopicPartition(topic, partition, low))
        reader.assign(assignments)
        key = history_id.encode()
        source_partition = None
        while True:
            message = reader.poll(1.0)
            if message is None:
                continue
            if error := message.error():
                if error.code() in (KafkaError._PARTITION_EOF, KafkaError._TIMED_OUT):
                    continue
                raise RuntimeError(f"Kafka read failed ({error.name()}).")
            if message.key() != key:
                continue
            partition = message.partition()
            if source_partition is not None and partition != source_partition:
                raise ValueError("The same FAB history spans more than one Kafka partition.")
            source_partition = partition
            value = message.value()
            if not value or len(value) > 128 * 1024:
                raise ValueError("The Kafka source record is empty or oversized.")
            sys.stdout.buffer.write(base64.b64encode(value) + b"\n")
            sys.stdout.buffer.flush()
    finally:
        reader.close()


if __name__ == "__main__":
    try:
        read_history(*sys.argv[1:])
    except (OSError, ValueError, RuntimeError) as error:
        sys.exit(f"[OHT KAFKA] {error}")