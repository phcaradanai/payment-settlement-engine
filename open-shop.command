#!/bin/sh
# Double-click this file on a Mac to open the shop, or run `sh open-shop.command` on Linux. The guide: docs/shop/README.th.md
exec sh "$(dirname "$0")/deploy/shop/shop.sh"
