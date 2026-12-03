#!/bin/sh
set -eu
cd "$(dirname "$0")"
state=/var/lib/pisces-mirror
service_user=pisces-mirror
if ! id "$service_user" >/dev/null 2>&1; then
    useradd --system --user-group --no-create-home --shell /usr/sbin/nologin "$service_user"
fi
install -d -m 0755 /opt/pisces-mirror
install -m 0644 sync.py /opt/pisces-mirror/sync.py
install -d -m 0755 "$state"
install -d -m 0700 -o "$service_user" -g "$service_user" "$state/private"
install -d -m 0755 -o "$service_user" -g "$service_user" "$state/public"
key="$state/private/signing.pem"
if [ ! -s "$key" ]; then
    if [ -e "$state/public/latest.json" ]; then
        echo "Restore the original signing key before continuing." >&2
        exit 1
    fi
    runuser -u "$service_user" -- sh -ec '
        umask 077
        openssl genrsa -out "$1.new" 3072
        mv "$1.new" "$1"
    ' sh "$key"
fi
install -m 0644 pisces-mirror.service pisces-mirror.timer /etc/systemd/system/
install -m 0644 pisces-mirror.nginx /etc/nginx/snippets/pisces-mirror.conf
systemctl daemon-reload
systemctl enable --now pisces-mirror.timer
systemctl start pisces-mirror.service
# Only the public modulus is copied into the Windows build. OpenSSL's RSA
# key generation uses public exponent 65537 (AQAB).
python3 - "$key" <<'PY'
import base64, subprocess, sys
value = subprocess.check_output(["openssl", "rsa", "-in", sys.argv[1], "-noout", "-modulus"])
modulus = base64.b64encode(bytes.fromhex(value.decode().strip().split("=", 1)[1])).decode()
print(f"<RSAKeyValue><Modulus>{modulus}</Modulus><Exponent>AQAB</Exponent></RSAKeyValue>")
PY
