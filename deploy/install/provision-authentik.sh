#!/usr/bin/env bash
set -Eeuo pipefail
umask 077

script_dir=$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)
rotate=false
defer_presentation=false
bootstrap_defaults=false
instance_environment=
while [[ ${1:-} == --* ]]; do
  case "$1" in
    --rotate-token) rotate=true ;;
    --defer-presentation) defer_presentation=true ;;
    --bootstrap-oidc-defaults) bootstrap_defaults=true ;;
    --instance-env) instance_environment=${2:?missing instance environment}; shift ;;
    *) echo 'Unknown Authentik provisioning option.' >&2; exit 2 ;;
  esac
  shift
done
if [[ $rotate == true ]]; then defer_presentation=true; fi
output=${1:-}
[[ -n $output && $output == /* ]] || { echo 'Usage: provision-authentik.sh /absolute/private-output.env' >&2; exit 2; }
docker inspect database-platform-authentik-server >/dev/null 2>&1 || { echo 'Authentik server is not running.' >&2; exit 1; }
address_options=()
if [[ -n $instance_environment ]]; then address_options+=(--runtime-env "$instance_environment"); fi
if [[ -z ${WHALEDECK_INSTANCE_ADDRESS_PROFILE:-} && -z $instance_environment ]]; then
  echo 'Provide resolved instance addresses or --instance-env; existing providers are never assigned guessed hosts.' >&2
  exit 2
fi
profile=$(python3 -I "$script_dir/instance-addresses.py" profile "${address_options[@]}")

temporary=$(mktemp "${output}.tmp.XXXXXX")
trap 'rm -f -- "$temporary"' EXIT
if ! python3 -I "$script_dir/instance-addresses.py" provisioning-source --script "$script_dir/provision-authentik.py" | \
     docker exec -e "WHALEDECK_ROTATE_API_TOKEN=$rotate" -e "WHALEDECK_BOOTSTRAP_OIDC_DEFAULTS=$bootstrap_defaults" \
     -e "WHALEDECK_INSTANCE_ADDRESS_PROFILE=$profile" \
     -i database-platform-authentik-server ak shell --no-startup --no-imports \
     2>/dev/null | grep '^WHALEDECK_' > "$temporary"; then
  echo 'Authentik application provisioning did not complete.' >&2
  exit 1
fi

for key in \
  WHALEDECK_OIDC_INTERNAL_AUTHORITY WHALEDECK_OIDC_INTERNAL_CLIENT_ID WHALEDECK_OIDC_INTERNAL_CLIENT_SECRET \
  WHALEDECK_OIDC_EXTERNAL_AUTHORITY WHALEDECK_OIDC_EXTERNAL_CLIENT_ID WHALEDECK_OIDC_EXTERNAL_CLIENT_SECRET \
  WHALEDECK_AUTHENTIK_API_TOKEN WHALEDECK_AUTHENTIK_ADMIN_GROUP_ID; do
  grep -q "^${key}='[^']\+'$" "$temporary" || { echo "Authentik did not produce $key." >&2; exit 1; }
done
if [[ $rotate == false ]] && ! docker exec -e WHALEDECK_COMPLETE_SETUP=true -i database-platform-authentik-server ak shell --no-startup --no-imports \
     < "$script_dir/complete-authentik-setup.py" 2>/dev/null | grep '^AUTHENTIK_SETUP='; then
  echo 'Authentik did not confirm completion of initial setup.' >&2
  exit 1
fi
chmod 0600 "$temporary"
mv -T "$temporary" "$output"
trap - EXIT
if [[ $defer_presentation == false ]]; then
  python3 "$script_dir/sync-authentik-presentation.py" --env-file "$output"
  python3 "$script_dir/sync-authentik-branding.py" --env-file "$output" --apply
fi
echo "Whale Deck Authentik applications and API token are ready; private values were written to $output."
