#!/bin/sh
set -eu
set -f
export LC_ALL=C

# Include files are empty for the existing HTTP/IP deployment.
: > /tmp/whaledeck-https-map.conf
: > /tmp/whaledeck-panel-https.conf
: > /tmp/whaledeck-ide-server.conf

panel=${WHALEDECK_HTTPS_PANEL_HOST:-}
ide_hosts=${WHALEDECK_HTTPS_IDE_HOSTS:-}
[ -n "$panel$ide_hosts" ] || exit 0

valid_host() {
    case "$1" in '' | *[!a-z0-9.-]*) return 1 ;; esac
    [ "${#1}" -le 253 ] &&
        printf '%s\n' "$1" | grep -Eq '^([a-z0-9]([a-z0-9-]{0,61}[a-z0-9])?\.)+[a-z0-9]([a-z0-9-]{0,61}[a-z0-9])?$'
}

invalid_config() {
    printf '%s\n' 'The optional HTTPS Gateway requires distinct canonical panel and workspace DNS hosts.' >&2
    exit 1
}

valid_host "$panel" || invalid_config
case "$ide_hosts" in
    '' | ,* | *, | *,,* ) invalid_config ;;
esac

old_ifs=$IFS
IFS=,
set -- $ide_hosts
IFS=$old_ifs
[ "$#" -le 64 ] || invalid_config
names=
for host do
    valid_host "$host" || invalid_config
    [ "$host" != "$panel" ] || invalid_config
    case " $names " in *" $host "*) invalid_config ;; esac
    names="${names:+$names }$host"
done

tls='/run/whaledeck-gateway-tls'
for file in certificate.pem key.pem api-ca.pem; do
    [ -f "$tls/$file" ] && [ -r "$tls/$file" ] || {
        printf '%s\n' 'The optional HTTPS Gateway certificate files are unavailable.' >&2
        exit 1
    }
done

cat > /tmp/whaledeck-https-map.conf <<'CONFIG'
map "$scheme:$host" $whaledeck_reject_https_host {
    default 0;
    ~^https: 1;
CONFIG
printf '    https:%s 0;\n' "$panel" >> /tmp/whaledeck-https-map.conf
for host do
    printf '    http:%s 1;\n' "$host" >> /tmp/whaledeck-https-map.conf
done
printf '}\n' >> /tmp/whaledeck-https-map.conf

cat > /tmp/whaledeck-https-server-tls.conf <<'CONFIG'
ssl_certificate /run/whaledeck-gateway-tls/certificate.pem;
ssl_certificate_key /run/whaledeck-gateway-tls/key.pem;
proxy_ssl_trusted_certificate /run/whaledeck-gateway-tls/api-ca.pem;
proxy_ssl_verify on;
proxy_ssl_verify_depth 3;
proxy_ssl_server_name on;
proxy_ssl_name api.whaledeck.internal;
CONFIG

cat > /tmp/whaledeck-panel-https.conf <<'CONFIG'
listen 8443 ssl default_server;
http2 on;
include /tmp/whaledeck-https-server-tls.conf;
if ($whaledeck_reject_https_host) { return 421; }
CONFIG

{
    printf 'server {\n    listen 8443 ssl;\n    http2 on;\n    server_name %s;\n' "$names"
    cat <<'CONFIG'
    include /tmp/whaledeck-https-server-tls.conf;
    client_max_body_size 1m;
    error_log /dev/stderr crit;

    location / {
        proxy_pass $api_upstream;
        proxy_http_version 1.1;
        proxy_set_header Host $http_host;
        proxy_set_header Upgrade $http_upgrade;
        proxy_set_header Connection $connection_upgrade;
        proxy_set_header X-Forwarded-Host "";
        proxy_set_header X-Forwarded-Proto "";
        proxy_set_header X-Forwarded-For "";
        proxy_set_header X-WhaleDeck-Workspace-Ingress "1";
        proxy_buffering off;
        proxy_request_buffering off;
        proxy_redirect off;
        proxy_read_timeout 75s;
    }
}
CONFIG
} > /tmp/whaledeck-ide-server.conf
