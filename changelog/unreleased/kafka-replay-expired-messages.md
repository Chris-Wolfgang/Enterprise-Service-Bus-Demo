type: fix

Recovering the ERP on Kafka no longer waits forever when the broker has already deleted some of the messages to replay: the replay delivers those it still has.
