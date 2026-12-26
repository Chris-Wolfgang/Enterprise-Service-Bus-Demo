type: fix

Counting the messages that wait for an app on Kafka no longer fails when one of its topics was deleted from the broker: that topic counts as empty, and the others still count.
