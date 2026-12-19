#!/usr/bin/env sh
# macOS / Linux 启动脚本：需要 Node.js 22 或更高版本
cd "$(dirname "$0")" || exit 1
exec node server.js --open
