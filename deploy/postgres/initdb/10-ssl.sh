#!/bin/bash
# Runs once, when the data volume is first initialised.
#
# The server is reachable from the internet, so passwords must not travel in clear text.
# A self-signed certificate is enough for that: the app connects with SSL Mode=Require,
# which encrypts without checking who signed the certificate.
set -e

openssl req -new -x509 -days 3650 -nodes \
    -subj "/CN=modorganizer" \
    -keyout "$PGDATA/server.key" \
    -out "$PGDATA/server.crt"
chmod 600 "$PGDATA/server.key"

cat >> "$PGDATA/postgresql.conf" <<'EOF'

# --- FFXIV Mod Organizer ---
ssl = on
ssl_cert_file = 'server.crt'
ssl_key_file = 'server.key'
EOF

# The image allows plain TCP from anywhere. Only SSL from outside; local socket access
# (docker exec ... psql) stays as it is.
sed -i 's/^host all all all scram-sha-256$/hostssl all all all scram-sha-256/' "$PGDATA/pg_hba.conf"
