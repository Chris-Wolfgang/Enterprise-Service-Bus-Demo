type: internal

The bus now publishes through a message transport (`IMessageTransport`). The in-memory delivery and offline queueing moved out of `MonitorService` into a Mock provider, and every message carries a bus-wide sequence number for replay. The demo behaves as before.
