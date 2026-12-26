type: feature

The demo can now run on RabbitMQ Streams: choose it in the bus selector and restart. Each bus topic is a stream that every subscribing app reads from its own position, so an offline app's messages wait in the broker and the ERP crash and recovery works as on Kafka; set the broker with the `Bus:RabbitMQ` settings (default `localhost:5552`, the stream port).
