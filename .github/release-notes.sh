#!/usr/bin/env bash
set -euo pipefail
VERSION=$1
# 「開発記録.md」の、この版の「更新内容」を先頭に載せる
awk -v head="## v${VERSION%%-*}" '
  /^## / { on = index($0, head) == 1 && substr($0, length(head) + 1) !~ /^[0-9.]/; notes = 0 }
  /^### / { notes = $0 ~ /^### 更新内容[[:space:]]*$/ }
  on && notes { print; if ($0 ~ /^- [^[:space:]]/) found = 1 }
  END { if (!found) exit 1 }' docs/開発記録.md || {
  echo "::error::v${VERSION%%-*} の更新内容を開発記録に記入してください。" >&2
  exit 1
}
