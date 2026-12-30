#!/bin/bash
# Installiert oder aktualisiert das Programm als Dienst: sudo ./install.sh
# Entfernen: sudo ./install.sh --remove (die Daten in /var/lib/abgesucht bleiben)
set -euo pipefail
if [ "$(id -u)" != 0 ]; then
    echo "Bitte mit sudo starten: sudo ./install.sh"
    exit 1
fi
HERE=$(cd "$(dirname "$0")" && pwd)
PROGRAM=/opt/abgesucht
DATA=/var/lib/abgesucht

if [ "${1:-}" = "--remove" ]; then
    systemctl stop abgesucht 2>/dev/null || true
    systemctl disable abgesucht 2>/dev/null || true
    rm -rf "$PROGRAM" /etc/systemd/system/abgesucht.service
    systemctl daemon-reload
    echo "Entfernt. Die Daten liegen noch in $DATA."
    exit 0
fi

id abgesucht >/dev/null 2>&1 || useradd --system --user-group --home-dir "$DATA" --no-create-home --shell /usr/sbin/nologin abgesucht
install -d -o abgesucht -g abgesucht -m 700 "$DATA"
# Auch nach dem Zurückspielen einer Sicherung gehören die Daten dem Dienst
chown -R abgesucht:abgesucht "$DATA"
# Zuerst vollständig daneben, dann tauschen: bei vollem Speicher läuft die alte Version einfach weiter
rm -rf "$PROGRAM.neu"
mkdir -p "$PROGRAM.neu"
cp -r "$HERE/Abgesucht" "$HERE/wwwroot" "$HERE/appsettings.json" "$HERE"/*.so "$HERE/VERSION" "$HERE/LICENSE" "$HERE/LIZENZEN.txt" "$PROGRAM.neu/"
chown -R root:root "$PROGRAM.neu"
chmod -R go-w,a+rX "$PROGRAM.neu"
systemctl stop abgesucht 2>/dev/null || true
rm -rf "$PROGRAM"
mv "$PROGRAM.neu" "$PROGRAM"
install -m 644 "$HERE/abgesucht.service" /etc/systemd/system/abgesucht.service
systemctl daemon-reload
systemctl enable --quiet abgesucht
systemctl restart abgesucht

PORT=$(sed -nE 's/^Urls=.*:([0-9]+).*/\1/p' /etc/default/abgesucht 2>/dev/null | tail -1 || true)
PORT=${PORT:-5100}
for _ in $(seq 60); do
    if curl -sf "http://localhost:$PORT/api/session" >/dev/null 2>&1; then
        echo "Läuft. Im Browser öffnen: http://$(hostname -I | cut -d' ' -f1):$PORT oder http://$(hostname).local:$PORT"
        exit 0
    fi
    sleep 1
done
echo "Das Programm antwortet nicht auf Port $PORT. Die Ursache steht hier: sudo journalctl -u abgesucht -n 50"
exit 1
