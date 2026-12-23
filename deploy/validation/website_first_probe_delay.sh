#!/bin/sh
# QA only. Mounted inside an isolated test Agent, never in an installation.
set -eu
events=/var/lib/whaledeck-agent/probe-events
record_probe_event() {
    read -r uptime rest < /proc/uptime
    printf '%s %s\n' "$1" "$uptime" >> "$events"
}

if [ "${QA_REPLAY_TIMEOUT:-}" = 1 ]; then
    events=/var/lib/whaledeck-agent/replay-events
    case "$1" in
        create|start|restart|run) record_probe_event unexpected-write; exit 1 ;;
        network) if [ "${2:-}" != inspect ]; then record_probe_event unexpected-write; exit 1; fi ;;
        inspect)
            if [ "${#2}" = 64 ]; then
                for attempt in 1 2; do
                    if mkdir "/var/lib/whaledeck-agent/replay-$attempt" 2>/dev/null; then
                        record_probe_event delay
                        sleep 25
                        record_probe_event expired
                        exit 1
                    fi
                done
                record_probe_event inspect
            fi ;;
    esac
    exec /usr/local/bin/qa-docker "$@"
fi

case "$1" in
    network) if [ "${2:-}" = create ]; then record_probe_event network; fi ;;
    create) record_probe_event create ;;
    start) record_probe_event start ;;
    exec)
        if [ "${2:-}" = -i ] && [ "${4:-}" = /bin/busybox ] && [ "${5:-}" = nc ] &&
            [ "${8:-}" = 127.0.0.1 ] && [ "${9:-}" = 19999 ]; then
            if mkdir /var/lib/whaledeck-agent/first-health 2>/dev/null; then
                record_probe_event delay
                sleep 25
                record_probe_event expired
                exit 1
            fi
            record_probe_event health
        fi ;;
esac
exec /usr/local/bin/qa-docker "$@"
