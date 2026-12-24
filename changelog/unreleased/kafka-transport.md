type: feature

The demo can now run on Apache Kafka: choose it in the bus selector and restart. Each bus topic is a Kafka topic and each app a consumer group, so an offline app's messages wait in the broker; set the broker with `Bus:Kafka:BootstrapServers` (default `localhost:9092`).
