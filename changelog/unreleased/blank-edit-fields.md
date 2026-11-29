type: fix

The system tabs no longer save a customer with a blank name (the edit stays open instead), store a blank email or phone as not set rather than as an empty string, and every system ignores an empty Name in an incoming account update, as it already did for Email and Phone.
