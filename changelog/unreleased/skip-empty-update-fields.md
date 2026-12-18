type: fix

An `account.updated` that carries an empty field (for example a cleared Email box in Update Customer) no longer shows a change to that field in the monitor or blanks it in the customer list the dialogs prefill from, since no system applies an empty value.
