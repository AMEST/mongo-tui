#!/bin/sh
set -eu

directory=$(CDPATH= cd -- "$(dirname -- "$0")" && pwd -P)
launcher=$directory/mongo-tui-desktop
icon=$directory/mango-tui-256.png
test -x "$launcher"
test -f "$icon"

data_dir=${XDG_DATA_HOME:-"$HOME/.local/share"}
entry=$data_dir/mango-tui/mango-tui.desktop
menu_entry=$data_dir/applications/mango-tui.desktop
mkdir -p "$(dirname -- "$entry")" "$(dirname -- "$menu_entry")"

exec_path=$(printf '%s' "$launcher" | sed 's/[\"$`\\]/\\&/g; s/%/%%/g; s/\\/\\\\/g')
icon_path=$(printf '%s' "$icon" | sed 's/\\/\\\\/g')
cat > "$entry" <<EOF
[Desktop Entry]
Type=Application
Name=MangoTui
Exec="$exec_path"
Icon=$icon_path
Terminal=false
Categories=Development;Database;
EOF
ln -sfn "$entry" "$menu_entry"
printf '%s\n' "$menu_entry"
