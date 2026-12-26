# Running the demo on a real message broker

The demo starts on the **Mock In-Memory** bus, which needs nothing installed. It can also run on **Apache Kafka** or **RabbitMQ Streams**, in Docker or on a broker you already have.

## With Docker

Start one broker, from the repository root:

```bash
docker compose --profile kafka up -d --wait
```

```bash
docker compose --profile rabbitmq up -d --wait
```

Then run the app, pick the same bus in the selector at the top of the page, and restart the app. The bus is chosen once, at startup, so a new choice takes effect at the next start. The app's default settings match the compose file, so nothing else needs setting.

| Broker | Address | Notes |
|--------|---------|-------|
| Kafka | `127.0.0.1:9092` | One node, no authentication. |
| RabbitMQ | `localhost:5552` (stream protocol) | User `guest`, password `guest`. Management UI: <http://localhost:15672>. |

Both listen on this machine only and without encryption: they are for trying the demo, not for production.

The brokers keep their messages between runs, but the demo's own databases are in memory and start afresh with the app. To start the broker afresh too, delete its data, which cannot be undone:

```bash
docker compose --profile kafka --profile rabbitmq down --volumes
```

## If the broker is not reachable

The app still starts, and a banner says why the bus is unavailable. Start the broker or correct the settings, then restart the app.

## With your own broker

Settings are read from the usual .NET configuration sources: `src/EsbDemo.Web/appsettings.json`, environment variables (`Bus__RabbitMQ__Host`) and command-line arguments (`--Bus:RabbitMQ:Host broker.example.com`). The app creates the topics or streams it needs, so its user must be allowed to.

`Bus:Provider` is `Mock`, `Kafka` or `RabbitMQ`. The choice made in the selector is saved in `bus-settings.json` and **wins over every other source**. The file is in `%APPDATA%\EsbDemo` on Windows and `~/.config/EsbDemo` on Linux; `Bus:SettingsPath` moves it.

Keep passwords out of `appsettings.json`, which is in source control: use environment variables.

### Kafka (`Bus:Kafka`)

| Setting | Default | Meaning |
|---------|---------|---------|
| `BootstrapServers` | `127.0.0.1:9092` | The brokers, as a comma-separated `host:port` list. |
| `TopicPrefix` | `esbdemo.` | Bus topic `account.create` is Kafka topic `esbdemo.account.create`. |
| `ConsumerGroupPrefix` | `esbdemo.` | The CRM reads as group `esbdemo.CRM`. |
| `ReplicationFactor` | `1` | For the topics the app creates. Use 3 on a cluster. |
| `Retention` | `7.00:00:00` | How long the topics the app creates keep messages. |
| `StartupTimeout` | `00:00:10` | How long starting waits for the broker. |
| `Settings` | none | Any other [client setting](https://github.com/confluentinc/librdkafka/blob/master/CONFIGURATION.md), passed on unchanged. |

Authentication and TLS go in `Settings`. For example, for a broker with SASL over TLS:

```json
"Bus": {
  "Kafka": {
    "BootstrapServers": "broker.example.com:9093",
    "ReplicationFactor": 3,
    "Settings": {
      "security.protocol": "SASL_SSL",
      "sasl.mechanism": "PLAIN",
      "sasl.username": "esbdemo",
      "ssl.ca.location": "C:/certs/ca.pem"
    }
  }
}
```

Leave out `ssl.ca.location` when the machine already trusts the broker's certificate. Pass the password on its own, as many shells do not allow a dot in the name of a variable:

```bash
dotnet run --project src/EsbDemo.Web -- --Bus:Kafka:Settings:sasl.password "$KAFKA_PASSWORD"
```

### RabbitMQ Streams (`Bus:RabbitMQ`)

The broker needs the `rabbitmq_stream` plugin:

```bash
rabbitmq-plugins enable rabbitmq_stream
```

| Setting | Default | Meaning |
|---------|---------|---------|
| `Host` | `localhost` | The broker, or a cluster's load balancer. Every connection goes through this address. |
| `Port` | `5552` | The port of the stream protocol, not the AMQP port (5672). With TLS it is usually 5551. |
| `VirtualHost` | `/` | The virtual host. |
| `UserName`, `Password` | `guest` | A broker accepts `guest` only from its own machine unless it is configured otherwise. |
| `UseTls` | `false` | Connect with TLS. This machine must trust the broker's certificate, and it must be valid for `Host`. |
| `StreamPrefix` | `esbdemo.` | Bus topic `account.create` is stream `esbdemo.account.create`. |
| `Retention` | `7.00:00:00` | How long the streams the app creates keep messages. |
| `Timeout` | `00:00:10` | How long starting, publishing a message and stopping each wait for the broker. |

## Retention and recovery

When the ERP crashes, it goes back to its last backup and the messages sent since then are replayed to it in their original order, so every customer and order gets the number it had before. That works only while the broker still has those messages, so `Retention` must cover the time between ERP backups (`Erp:SnapshotInterval`, 15 minutes by default) plus the longest outage you expect. Seven days is far more than the demo needs.

`Retention` applies when the app creates a topic or stream. Changing it later does not change the ones that already exist; change those on the broker. Both brokers delete whole segments of old messages at a time, so messages can stay longer than `Retention`.
