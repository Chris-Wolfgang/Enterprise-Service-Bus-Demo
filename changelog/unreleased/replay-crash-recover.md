type: feature

Messages can be replayed: the bus delivers an app's messages again in their original order (by a global sequence number), on the Mock and on Kafka. A replay includes every message published before it, even one Kafka has not stored yet. The ERP tab gains a crash-and-recover demo: the ERP is backed up every 15 minutes (`Erp:SnapshotInterval`), *Crash ERP* restores it to the last backup and takes it offline, and *Recover* replays everything from the first request whose customer or order number the ERP lost, then checks that each replayed request got its original number back.
