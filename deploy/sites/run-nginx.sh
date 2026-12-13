#!/bin/sh
# Keep native nginx diagnostics out of container logs: they may contain URLs,
# headers, client addresses and paths. A private FIFO carries them in memory;
# only fixed JSON fault events reach stderr. nginx remains PID 1 for signals.
set -eu
umask 077

case "$#:${1:-}" in
    0:) configuration=/etc/nginx/nginx.conf ;;
    1:--managed-runtime) configuration=/runtime/current.conf ;;
    *) exit 1 ;;
esac

bridge_failed() {
    printf '%s\n' '{"component":"WhaleDeck.SiteHost","eventId":1802,"level":"Error","category":"diagnostic_bridge_failed"}' >&2
    exit 1
}

log_dir="$(mktemp -d /tmp/whaledeck-site-errors.XXXXXX 2>/dev/null)" || bridge_failed
mkfifo -m 600 "$log_dir/stderr" 2>/dev/null || bridge_failed
(
    while IFS= read -r diagnostic || [ -n "$diagnostic" ]; do
        printf '%s\n' '{"component":"WhaleDeck.SiteHost","eventId":1801,"level":"Error","category":"nginx_diagnostic"}' >&2
    done < "$log_dir/stderr"
) &

exec /usr/sbin/nginx -c "$configuration" -g 'daemon off;' 2> "$log_dir/stderr"
