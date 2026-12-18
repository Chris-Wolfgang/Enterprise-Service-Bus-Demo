type: fix

The app now checks `config/apps.json` and `config/topics.json` at startup: a missing or malformed file, an app or topic without a name, a name used twice or an auto-response missing `on` or `publish` stops the app with a one-line message naming the file and entry instead of a stack trace. The files may contain comments and trailing commas, and the account-create timeout message names the app configured to answer instead of always saying ERP.
