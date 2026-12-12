#!/usr/bin/env bash
# Only the disposable GitHub-hosted runner may repair its package sources.
# Never run this as an installation step on a user's workstation.
set -Eeuo pipefail

sources() {
  cat <<'SOURCES'
Types: deb
URIs: https://archive.ubuntu.com/ubuntu
Suites: resolute resolute-updates
Components: main restricted universe multiverse
Architectures: amd64
Signed-By: /usr/share/keyrings/ubuntu-archive-keyring.gpg

Types: deb
URIs: https://security.ubuntu.com/ubuntu
Suites: resolute-security
Components: main restricted universe multiverse
Architectures: amd64
Signed-By: /usr/share/keyrings/ubuntu-archive-keyring.gpg
SOURCES
}

configuration() {
  cat <<'CONFIGURATION'
// This disposable browser runner needs only signed Ubuntu dependencies.
// Preserve every original source file; subsequent Playwright apt commands
// use the same isolated official-source selection automatically.
Dir::Etc::sourcelist "/dev/null";
Dir::Etc::sourceparts "/etc/apt/whaledeck-ci-browser.sources.d";
CONFIGURATION
}

if [[ ${1:-} == --print-sources && $# == 1 ]]; then sources; exit 0; fi
if [[ ${1:-} == --print-configuration && $# == 1 ]]; then configuration; exit 0; fi
if (( $# != 0 )) || [[ ${GITHUB_ACTIONS:-} != true || ${RUNNER_ENVIRONMENT:-} != github-hosted || ${RUNNER_OS:-} != Linux ]]; then
  printf 'Browser APT preparation is restricted to disposable GitHub-hosted Linux runners.\n' >&2
  exit 64
fi

source /etc/os-release
if [[ $ID != ubuntu || $VERSION_ID != 26.04 ]]; then
  printf 'No Ubuntu 26.04 package-source repair applies to this runner.\n'
  exit 0
fi
[[ $(dpkg --print-architecture) == amd64 ]]
[[ -r /usr/share/keyrings/ubuntu-archive-keyring.gpg ]]
apt_options=(-o Acquire::Retries=3 -o Acquire::https::Timeout=30 -o APT::Update::Error-Mode=any)
fonts=(fonts-unifont xfonts-cyrillic xfonts-scalable fonts-ipafont-gothic fonts-wqy-zenhei fonts-tlwg-loma-otf fonts-freefont-ttf)
available() {
  local package
  for package in "${fonts[@]}"; do
    if ! apt-cache policy "$package" | awk '$1 == "Candidate:" && $2 != "(none)" { found = 1 } END { exit !found }'; then
      return 1
    fi
  done
}

# An unrelated preinstalled Microsoft source can fail with403 before any
# browser test. Browser packages do not require it. Keep original source files
# intact and use this signed selection for both this update and Playwright's
# later apt-get update/install in this same disposable job.
browser_sources=$(mktemp)
browser_configuration=$(mktemp)
retained_sources=$(mktemp)
trap 'rm -f -- "$browser_sources" "$browser_configuration" "$retained_sources"' EXIT
sources > "$browser_sources"
configuration > "$browser_configuration"
script_root=$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)
python3 -B -I "$script_root/prepare-browser-apt.py" > "$retained_sources"
sudo -n install -d -o root -g root -m 0755 /etc/apt/whaledeck-ci-browser.sources.d
sudo -n install -o root -g root -m 0644 -- "$browser_sources" /etc/apt/whaledeck-ci-browser.sources.d/ubuntu.sources
sudo -n install -o root -g root -m 0644 -- "$retained_sources" /etc/apt/whaledeck-ci-browser.sources.d/runner-ubuntu.sources
sudo -n install -o root -g root -m 0644 -- "$browser_configuration" /etc/apt/apt.conf.d/99zz-whaledeck-ci-browser-sources
sudo -n apt-get "${apt_options[@]}" update
apt-cache policy "${fonts[@]}"
if ! available; then
  printf 'Required browser font candidates are still missing; browser tests cannot proceed.\n' >&2
  exit 1
fi
