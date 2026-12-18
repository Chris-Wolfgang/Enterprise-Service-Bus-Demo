type: fix

A new account now gets the ERP's next free customer number instead of a random `CUST####`, and an `account.created` whose number already belongs to another customer marks the request `Failed` and leaves that customer's record and data unchanged.
