type: feature

The demo runs only on a real message broker: Kafka, now the default, or RabbitMQ Streams. The Mock in-memory bus is gone, so start a broker first (`docker compose --profile kafka up -d --wait`); without one the app starts, shows a banner and publishes nothing.
