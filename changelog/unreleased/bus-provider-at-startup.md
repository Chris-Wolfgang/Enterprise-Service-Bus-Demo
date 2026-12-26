type: feature

The bus selector now lists Kafka, the default, and RabbitMQ Streams and saves the choice to `bus-settings.json` in your app-data folder; restart the app to switch. The provider is fixed while the app runs (`Bus:Provider`), *Reset log* clears the log without changing it, and a bus that cannot start shows a banner and disables publishing.
