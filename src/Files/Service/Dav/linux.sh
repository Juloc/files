#!/bin/sh
# Files: set this computer up, for the person who runs it (no administrator rights).
#
#   the command of the page "Use as a drive"                set up: it shows a link and a number, you allow it in Files (on your phone)
#   the same command with  --name "Work laptop"  at its end how this computer is called in Files (else its own name)
#   the same command with  --key  at its end                the other way: paste a key from the page
#   the same command with  --remove  at its end             take everything away again
#
# It fetches the key of this computer once you allowed it, or asks for it (never a parameter, never in the history of the shell),
# keeps it in the keyring (secret-tool) or else in ~/.config/files-drive/key, readable only by you, and adds:
#   - "Send to Files" in the right-click menu of Thunar, Nautilus and Nemo
#   - the drive (gio mount), a bookmark in the side bar and the reconnect at sign-in
# curl gets the key and the secret of the request on its standard input only, so they never show in the list of processes.
set -eu

APP='@APP_ADDRESS@'

# all of it is in main, called in the last line: a script that arrived only in part does nothing
main() {

case "${LC_ALL:-${LC_MESSAGES:-${LANG:-}}}" in de*) de=1 ;; *) de=0 ;; esac
t() { if [ "$de" = 1 ]; then printf '%s' "$1"; else printf '%s' "$2"; fi; }
say() { printf '%s\n' "$(t "$1" "$2")"; }
fail() { printf '%s\n' "$(t "$1" "$2")" >&2; exit 1; }
data=${XDG_DATA_HOME:-$HOME/.local/share}
conf=${XDG_CONFIG_HOME:-$HOME/.config}
own=$data/files-drive
cfg=$conf/files-drive
drive="davs://files@${APP#https://}/dav/"
marks=$conf/gtk-3.0/bookmarks
thunar=$data/Thunar/sendto/files-drive.desktop
autostart=$conf/autostart/files-drive.desktop

address_of() { if [ -f "$cfg/address" ]; then cat "$cfg/address"; fi; }
drive_of() { printf 'davs://files@%s/dav/' "${1#https://}"; }
problems=''
problem() { problems="$problems$(t "$1" "$2")
"; }
# whether a file is one this script made: it carries a line of its own
ours() { [ -f "$1" ] && [ -n "$(sed -n '/^# files-drive-made$/p' "$1" 2>/dev/null)" ]; }

remove_bookmark() {
    [ -f "$marks" ] || return 0
    # written into the file, so a link stays a link
    if awk -v u="$1" '$1 != u' "$marks" >"${cfg:?}.bookmarks.tmp" && cat "${cfg:?}.bookmarks.tmp" >"$marks"; then
        if [ -f "$cfg/bookmarks-made" ] && [ ! -s "$marks" ]; then rm -f "${marks:?}"; fi
    else
        problem "Das Lesezeichen für $1 ließ sich nicht entfernen ($marks)." "The bookmark for $1 could not be removed ($marks)."
    fi
    rm -f "${cfg:?}.bookmarks.tmp"
}

# everything that belongs to one address of the app: the drive, the key in the keyring, the bookmark
forget() {
    old_drive=$(drive_of "$1")
    if command -v gio >/dev/null 2>&1 && gio info "$old_drive" >/dev/null 2>&1; then
        gio mount -u "$old_drive" >/dev/null 2>&1 || true
        if gio info "$old_drive" >/dev/null 2>&1; then
            problem "Das Laufwerk $old_drive ist noch verbunden (vielleicht ist noch eine Datei offen). Wirf es in der Dateiverwaltung aus." "The drive $old_drive is still connected (a file may still be open). Eject it in the file manager."
        fi
    fi
    if command -v secret-tool >/dev/null 2>&1; then
        secret-tool clear files-drive "$1" >/dev/null 2>&1 || true
        if [ -n "$(secret-tool lookup files-drive "$1" 2>/dev/null)" ]; then
            problem "Der Schlüssel für $1 liegt noch im Schlüsselbund." "The key for $1 is still in the keyring."
        fi
    fi
    if [ -d "$cfg" ]; then remove_bookmark "$old_drive"; fi
}

remove_all() {
    before=$(address_of)
    if [ -n "$before" ] && [ "$before" != "$APP" ]; then forget "$before"; fi
    forget "$APP"
    rm -f "${thunar:?}" "${autostart:?}" "${own:?}/send" "${own:?}/mount"
    for manager in nautilus nemo; do
        for name in 'An Dateien senden' 'Send to Files'; do
            script=${data:?}/${manager:?}/scripts/${name:?}
            if ours "$script"; then rm -f "${script:?}"; fi
        done
    done
    # only the folders this script made, the deepest first, and only when empty
    made=''
    if [ -f "$cfg/made-folders" ]; then made=$(sort -r "$cfg/made-folders"); fi
    rm -f "${cfg:?}/key" "${cfg:?}/address" "${cfg:?}/made-folders" "${cfg:?}/bookmarks-made"
    printf '%s\n' "$made" | while IFS= read -r folder; do
        if [ -n "$folder" ]; then rmdir "$folder" 2>/dev/null || true; fi
    done
}

# the words behind the command; the first one stands in $0 when the script was started as  sh -c "$script" --remove
case $0 in --*) set -- "$0" "$@" ;; esac
way=allow
name=''
while [ "$#" -gt 0 ]; do
    case $1 in
        --remove) way=remove ;;
        --key) way=key ;;
        --name) name=${2:-}; if [ "$#" -gt 1 ]; then shift; fi ;;
        --name=*) name=${1#--name=} ;;
        # not repeated: it may be a key that was pasted here
        *) fail 'Hinter dem Befehl gibt es nur --name, --key und --remove. Einen Schlüssel dort nie einfügen.' 'Behind the command there are only --name, --key and --remove. Never paste a key there.' ;;
    esac
    shift
done

if [ "$way" = remove ]; then
    remove_all
    if [ -n "$problems" ]; then
        say 'Nicht alles ließ sich entfernen:' 'Not everything could be removed:' >&2
        printf '%s' "$problems" >&2
        say 'Trenne den Computer in Dateien, dann gilt der Schlüssel nicht mehr.' 'Disconnect the computer in Files, then the key no longer works.' >&2
        exit 1
    fi
    say 'Alles von Dateien ist von diesem Computer entfernt. Trenne den Computer auch in Dateien.' \
        'Everything of Files is gone from this computer. Also disconnect the computer in Files.'
    exit 0
fi

if ! command -v curl >/dev/null 2>&1; then
    # the key was not asked for yet: a person must not paste it into the shell
    if [ "$way" = key ]; then say 'Den Schlüssel hier nicht einfügen.' 'Do not paste the key here.' >&2; fi
    fail 'curl fehlt. Installiere das Paket „curl“ und starte noch einmal.' 'curl is missing. Install the package "curl" and start again.'
fi

unset key device answer code
key=''

# ---- the way with a key: typed unseen ----
paste_key() {
    t 'Schlüssel aus Dateien einfügen (er bleibt unsichtbar), dann Enter: ' 'Paste the key from Files (it stays hidden), then Enter: ' >&2
    if [ -t 0 ]; then
        shown=$(stty -g)
        trap 'stty "$shown"' EXIT
        trap 'exit 130' INT TERM
        stty -echo
        IFS= read -r key || key=''
        stty "$shown"
        trap - EXIT INT TERM
    else
        IFS= read -r key || key=''
    fi
    printf '\n' >&2
    key=$(printf '%s' "$key" | tr -d ' \t\r')
    case $key in
        '' | *[!A-Za-z0-9_.~+=/-]*) fail 'Das ist kein Schlüssel.' 'That is no key.' ;;
    esac
}

# ---- the way with "Allow": a request, a link and a number, then one question every few seconds until the person answered ----

# posts one field (its name, its value) to a door of Files: the lines of the answer in $answer, the status in $code. The value goes through standard input; no redirect is followed
post() {
    answer=$(printf 'data-urlencode = "%s=%s"\n' "$2" "$3" |
        curl -q -s -K - --proto '=https' --connect-timeout 20 --max-time 60 --max-filesize 65536 -w '\n%{http_code}' -X POST "$APP$1") || { answer=''; code=000; return 0; }
    code=$(printf '%s\n' "$answer" | sed -n '$p')
    answer=$(printf '%s\n' "$answer" | sed '$d')
}

# the first line of the answer that begins with this word, without it, and without anything a terminal would obey
line() { printf '%s\n' "$answer" | sed -n "s/^$1 //p" | sed -n 1p | tr -d '\000-\037\177'; }

# the link as a QR code, only where it can be read: a terminal wide enough that shows UTF-8. Dark on light, whatever the colours of the terminal are
draw_qr() {
    [ -t 1 ] || return 0
    case "${TERM:-dumb}" in dumb | linux) return 0 ;; esac
    case "${LC_ALL:-${LC_CTYPE:-${LANG:-}}}" in *[Uu][Tt][Ff]8* | *[Uu][Tt][Ff]-8*) ;; *) return 0 ;; esac
    code_lines=$(printf '%s\n' "$answer" | sed -n 's/^qr \([0-3]\{1,\}\)$/\1/p')
    [ -n "$code_lines" ] || return 0
    size=$(stty size 2>/dev/null </dev/tty) || return 0
    first=${code_lines%%
*}
    [ "${size#* }" -ge "$((${#first} + 2))" ] || return 0
    printf '\n'
    printf '%s\n' "$code_lines" | sed -e 's/0/ /g' -e 's/1/▀/g' -e 's/2/▄/g' -e 's/3/█/g' | while IFS= read -r row; do printf '  \033[38;5;16;48;5;231m%s\033[0m\n' "$row"; done
}

ask_to_allow() {
    [ -n "$name" ] || name=$(uname -n 2>/dev/null) || name=''
    # a quote or a backslash would end the value in curl's configuration
    name=$(printf '%s' "$name" | tr -d '\000-\037\177"\\')
    [ -n "$name" ] || name=Computer
    post /clients/connect name "$name"
    case $code in
        200) ;;
        000) fail "Keine Verbindung zu $APP." "No connection to $APP." ;;
        429) fail 'Von hier kamen gerade zu viele Anfragen. Warte zehn Minuten und starte noch einmal.' 'Too many requests came from here just now. Wait ten minutes and start again.' ;;
        503) fail 'Gerade warten zu viele Computer. Versuche es später noch einmal, oder nimm in Dateien „Anders verbinden“.' 'Too many computers are waiting right now. Try again later, or use "Connect another way" in Files.' ;;
        *) fail "Dateien hat mit Fehler $code geantwortet. Versuche es später noch einmal." "Files answered with error $code. Try again later." ;;
    esac
    device=$(line device)
    number=$(line number)
    link=$(line link)
    wait=$(line wait)
    case $device in '' | *[!A-Za-z0-9_-]*) odd ;; esac
    case $number in [0-9][0-9][0-9][0-9]) ;; *) odd ;; esac
    case $link in "$APP"/*) ;; *) odd ;; esac
    case $link in *[!A-Za-z0-9:/.?=_-]*) odd ;; esac
    case $wait in [1-9] | [1-5][0-9]) ;; *) wait=5 ;; esac

    say 'Öffne diesen Link am Handy (oder hier im Browser):' 'Open this link on your phone (or here in the browser):'
    printf '\n  %s\n' "$link"
    draw_qr
    printf '\n'
    say "Gib dort diese Nummer ein: $number" "Type this number there: $number"
    say 'Tippe dann auf „Erlauben“. Ich warte zehn Minuten (Abbrechen: Strg+C).' 'Then tap "Allow". I wait for ten minutes (to stop: Ctrl+C).'

    trap 'printf "\n" >&2; fail "Abgebrochen. Dieser Computer ist nicht verbunden." "Stopped. This computer is not connected."' INT TERM HUP
    lost=0
    waited=0
    while :; do
        sleep "$wait"
        # the server ends it after ten minutes; this only for a server that never does
        waited=$((waited + wait))
        [ "$waited" -le 1200 ] || odd
        post /clients/connect/ask device "$device"
        case $code in
            200) lost=0 ;;
            429) wait=$((wait + 5)); continue ;;
            # the line may be gone for a moment
            000 | 5??)
                lost=$((lost + 1))
                [ "$lost" -lt 10 ] || fail "Die Verbindung zu $APP ist weg. Starte noch einmal." "The connection to $APP is lost. Start again."
                continue
                ;;
            *) odd ;;
        esac
        case $(line state) in
            waiting) ;;
            slower) wait=$((wait + 1)) ;;
            key) break ;;
            denied) fail 'Nicht erlaubt. Dieser Computer ist nicht verbunden.' 'Not allowed. This computer is not connected.' ;;
            expired) fail 'Die zehn Minuten sind um, ohne dass es jemand erlaubt hat. Starte noch einmal.' 'The ten minutes are over and nobody allowed it. Start again.' ;;
            used) fail "Der Zugang wurde schon einmal abgeholt und kam hier nicht an. Trenne den neuen Computer in Dateien und starte noch einmal." 'The access was already fetched once and did not arrive here. Disconnect the new computer in Files and start again.' ;;
            *) odd ;;
        esac
    done
    key=$(line key)
    person=$(line person)
    answer=''
    device=''
    trap 'printf "\n" >&2; fail "Abgebrochen. Trenne den neuen Computer in Dateien und starte noch einmal." "Stopped. Disconnect the new computer in Files and start again."' INT TERM HUP
    case $key in '' | *[!A-Za-z0-9_-]*) odd ;; esac
    say "Erlaubt. Dieser Computer ist jetzt mit den Dateien von „$person“ verbunden. Bist du das nicht, starte den Befehl noch einmal mit --remove am Ende." \
        "Allowed. This computer is now connected to the files of \"$person\". If that is not you, start the command again with --remove at its end."
}
odd() { fail 'Dateien hat unerwartet geantwortet. Versuche es später noch einmal.' 'Files gave an answer I do not understand. Try again later.'; }

if [ "$way" = key ]; then paste_key; else ask_to_allow; fi

# ---- the key is checked before anything is written ----
# a key that was fetched and is not kept stays in the list of Files: say so
not_kept() { [ "$way" = key ] || say 'Trenne den neuen Computer in Dateien, bevor du noch einmal startest.' 'Disconnect the new computer in Files before you start again.' >&2; }
code=$(printf 'user = "files:%s"\n' "$key" | curl -q -sS -K - --proto '=https' --connect-timeout 20 -o /dev/null -w '%{http_code}' -X PROPFIND -H 'Depth: 0' "$APP/dav") || code=000
case $code in
    207) ;;
    401) not_kept; fail 'Der Schlüssel stimmt nicht oder gilt nicht mehr.' 'The key is wrong or no longer valid.' ;;
    000) not_kept; fail "Keine Verbindung zu $APP." "No connection to $APP." ;;
    *) not_kept; fail "Dateien hat mit Fehler $code geantwortet. Versuche es später noch einmal." "Files answered with error $code. Try again later." ;;
esac

# the key was fetched and is not kept yet: whatever stops the script here (a full disk, a folder that may not be written) says what to do
unkept() { [ "$kept" = 1 ] || { say 'Einrichten ging nicht: Auf diesem Computer ließ sich nichts speichern (Platte voll, oder ein Ordner ist nicht beschreibbar).' 'Setting up failed: nothing could be saved on this computer (the disk is full, or a folder may not be written).' >&2; not_kept; }; }
kept=0
trap 'unkept' EXIT

# ---- the folders this script makes are written down, so --remove takes them away ----
umask 077
made=''
mk() {
    [ -d "$1" ] && return 0
    mk "$(dirname "$1")"
    mkdir "$1"
    made="$made$1
"
}
mk "$cfg"
mk "$own"
mk "$(dirname "$thunar")"
mk "$data/nautilus/scripts"
mk "$data/nemo/scripts"
printf '%s' "$made" >>"$cfg/made-folders"
made=''

# ---- the address is remembered; what belonged to a former one goes ----
before=$(address_of)
if [ -n "$before" ] && [ "$before" != "$APP" ]; then
    forget "$before"
    printf '%s' "$problems" >&2
    problems=''
fi
printf '%s\n' "$APP" >"$cfg/address"

# ---- the key is kept ----
if command -v secret-tool >/dev/null 2>&1; then
    if printf '%s' "$key" | secret-tool store --label='Files' files-drive "$APP" >/dev/null 2>&1 &&
        [ "$(secret-tool lookup files-drive "$APP" 2>/dev/null)" = "$key" ]; then
        kept=1
        rm -f "${cfg:?}/key"
    fi
fi
if [ "$kept" = 0 ]; then
    if command -v secret-tool >/dev/null 2>&1; then secret-tool clear files-drive "$APP" >/dev/null 2>&1 || true; fi
    rm -f "${cfg:?}/key"
    printf '%s\n' "$key" >"$cfg/key"
    chmod 600 "$cfg/key"
    if command -v secret-tool >/dev/null 2>&1; then
        say "Der Schlüsselbund nahm den Schlüssel nicht an. Er liegt in der geschützten Datei $cfg/key, lesbar nur für dich." \
            "The keyring did not take the key. It is in the protected file $cfg/key, readable only by you."
    fi
fi

# the key is where it belongs: from here on an interruption loses nothing, the command can simply be started again
kept=1
trap - EXIT INT TERM HUP

# a text as one word of a shell script
quoted() { printf "'%s'" "$(printf '%s' "$1" | sed "s/'/'\\\\''/g")"; }

# what both helper scripts begin with: the address, and how the key is read
head_of_helper() {
    printf '#!/bin/sh\n# made by %s/clients/linux.sh; --remove there takes it away\nset -eu\n' "$APP"
    printf 'APP=%s\nkeyfile=%s\n' "$(quoted "$APP")" "$(quoted "$cfg/key")"
    cat <<'HEAD'
case "${LC_ALL:-${LC_MESSAGES:-${LANG:-}}}" in de*) de=1 ;; *) de=0 ;; esac
t() { if [ "$de" = 1 ]; then printf '%s' "$1"; else printf '%s' "$2"; fi; }
unset key
key=''
if command -v secret-tool >/dev/null 2>&1; then key=$(secret-tool lookup files-drive "$APP" 2>/dev/null) || key=''; fi
if [ -z "$key" ] && [ -r "$keyfile" ]; then IFS= read -r key <"$keyfile" || true; fi
HEAD
}

{
    head_of_helper
    cat <<'SEND'
BIG=20971520

# a file name as mere text in a message of the desktop, which reads markup and backslash escapes
plain() { printf '%s' "$1" | sed -e 's/\\/\\\\/g' -e 's/&/\&amp;/g' -e 's/</\&lt;/g' -e 's/>/\&gt;/g'; }

# title, text: on the terminal and as a message of the desktop
note() {
    printf '%s: %s\n' "$1" "$2" >&2
    command -v notify-send >/dev/null 2>&1 || return 0
    notify-send -a Files -i document-send -- "$1" "$(plain "$2")" >/dev/null 2>&1 || true
}

progress() {
    notify-send -a Files -i document-send -h string:x-canonical-private-synchronous:files-drive -h "int:value:$2" -- \
        "$(t 'Wird gesendet' 'Sending')" "$(plain "$1") ($2 %)" >/dev/null 2>&1 || true
}

wrong() { note "$(t 'Nicht gesendet' 'Not sent')" "$1"; failed=$((failed + 1)); }

if [ -z "$key" ]; then
    note "$(t 'Nicht gesendet' 'Not sent')" "$(t 'Kein Schlüssel gefunden. Verbinde den Computer in Dateien neu.' 'No key found. Connect the computer in Files again.')"
    exit 1
fi
if [ -n "${FILES_SEND_UNCLEAR:-}" ]; then
    note "$(t 'Nicht gesendet' 'Not sent')" "$(t 'Die Auswahl ist nicht eindeutig (zum Beispiel ein Zeilenumbruch in einem Namen). Es wurde nichts gesendet.' 'The selection is not clear (for example a line break in a name). Nothing was sent.')"
    exit 1
fi
[ "$#" -gt 0 ] || { note "$(t 'Nicht gesendet' 'Not sent')" "$(t 'Es ist keine Datei gewählt.' 'No file is chosen.')"; exit 1; }

tmp=$(mktemp -d)
trap 'rm -rf "${tmp:?}"' EXIT
trap 'exit 130' INT TERM

# one file: its path, then the address it goes to; the answer is in $tmp/answer, the status in $tmp/status
put() {
    printf 'user = "files:%s"\n' "$key" | curl -q -g -K - --proto '=https' --connect-timeout 20 -o "$tmp/answer" -w '%{http_code}' -T "$1" --url "$2" >"$tmp/status" 2>"$tmp/meter"
}

sent=0
failed=0
last=''
for file in "$@"; do
    case $file in /*) ;; *) file=./$file ;; esac
    name=${file%/}
    name=${name##*/}
    if command -v iconv >/dev/null 2>&1 && ! printf '%s' "$name" | iconv -f UTF-8 -t UTF-8 >/dev/null 2>&1; then
        name=$(printf '%s' "$name" | LC_ALL=C tr -c ' -~' '?')
        wrong "$(t "„$name“: Der Name ist kein gültiges UTF-8 (alte Zeichenkodierung). Benenne die Datei um und sende sie noch einmal." "\"$name\": the name is not valid UTF-8 (an old character encoding). Rename the file and send it again.")"
        continue
    fi
    if [ -d "$file" ]; then
        wrong "$(t "„$name“ ist ein Ordner. Es lassen sich nur Dateien senden." "\"$name\" is a folder. Only files can be sent.")"
        continue
    fi
    if [ ! -f "$file" ] || [ ! -r "$file" ]; then
        wrong "$(t "„$name“ lässt sich nicht lesen." "\"$name\" cannot be read.")"
        continue
    fi
    address="$APP/dav/inbox/$(printf '%s' "$name" | od -An -v -tx1 | tr -d ' \n' | sed 's/../%&/g')"
    : >"$tmp/status"
    if [ "$(wc -c <"$file")" -gt "$BIG" ] && command -v notify-send >/dev/null 2>&1; then
        progress "$name" 0
        put "$file" "$address" &
        running=$!
        while kill -0 "$running" 2>/dev/null; do
            sleep 1
            # the meter of curl: the fifth column is how much of the upload is through, in percent
            percent=$(tr '\r' '\n' <"$tmp/meter" | awk 'NF >= 12 && $5 ~ /^[0-9]+$/ { p = $5 } END { print p + 0 }')
            progress "$name" "$percent"
        done
        wait "$running" || true
    else
        put "$file" "$address" || true
    fi
    status=$(cat "$tmp/status")
    case $status in
        201)
            sent=$((sent + 1))
            last=$(cat "$tmp/answer")
            ;;
        401) wrong "$(t "„$name“: Der Schlüssel gilt nicht mehr. Verbinde den Computer in Dateien neu." "\"$name\": the key is no longer valid. Connect the computer in Files again.")" ;;
        400 | 403) wrong "$(t "„$name“: Diesen Namen nimmt Dateien nicht an (zum Beispiel ein Punkt am Anfang)." "\"$name\": Files does not take this name (for example a dot in front).")" ;;
        423) wrong "$(t "„$name“: Der Eingang ist gerade von einem anderen Computer gesperrt. Versuche es später noch einmal." "\"$name\": another computer holds a lock on the inbox. Try again later.")" ;;
        413) wrong "$(t "„$name“ ist zu groß." "\"$name\" is too large.")" ;;
        429 | 503) wrong "$(t "„$name“: Dateien ist gerade beschäftigt. Versuche es gleich noch einmal." "\"$name\": Files is busy. Try again in a moment.")" ;;
        '' | 000 | 100) wrong "$(t "„$name“: Keine Verbindung zu Dateien." "\"$name\": no connection to Files.")" ;;
        *) wrong "$(t "„$name“: Fehler $status. Versuche es noch einmal." "\"$name\": error $status. Try again.")" ;;
    esac
done

if [ "$sent" -eq 1 ]; then
    note "$(t 'Gesendet' 'Sent')" "$last"
elif [ "$sent" -gt 1 ]; then
    note "$(t 'Gesendet' 'Sent')" "$(t "$sent Dateien" "$sent files")"
fi
[ "$failed" -eq 0 ]
SEND
} >"$own/send"
chmod 700 "$own/send"

# ---- "Send to" in the right-click menu ----
label=$(t 'An Dateien senden' 'Send to Files')
# the Exec line of a desktop file: in quotes, with its own marks escaped
exec_word() { printf '"%s"' "$(printf '%s' "$1" | sed -e 's/\\/\\\\\\\\/g' -e 's/["`$]/\\\\&/g' -e 's/%/%%/g')"; }
{
    printf '[Desktop Entry]\nType=Application\nVersion=1.0\nName=%s\nIcon=document-send\n' "$label"
    printf 'Exec=%s %%F\n' "$(exec_word "$own/send")"
} >"$thunar"
kept_own=''
for manager in nautilus nemo; do
    for name in 'An Dateien senden' 'Send to Files'; do
        script=${data:?}/${manager:?}/scripts/${name:?}
        if ours "$script"; then rm -f "${script:?}"; fi
    done
    script=$data/$manager/scripts/$label
    # a script of the person's own with this name stays as it is
    if [ -e "$script" ] || [ -L "$script" ]; then
        kept_own="$kept_own $script"
        continue
    fi
    {
        printf '#!/bin/sh\n# files-drive-made\n# made by %s/clients/linux.sh\n' "$APP"
        cat <<'CHOSEN'
chosen=${NAUTILUS_SCRIPT_SELECTED_FILE_PATHS:-${NEMO_SCRIPT_SELECTED_FILE_PATHS:-}}
if [ -n "$chosen" ]; then
    # one path a line; a line break in a name would make other paths of it, so every line must be a file that is there and there must be as many as were chosen
    count=$#
    set -f
    IFS='
'
    set -- $chosen
    unset IFS
    if [ "$count" -gt 0 ] && [ "$count" -ne "$#" ]; then export FILES_SEND_UNCLEAR=1; fi
    for path in "$@"; do
        case $path in /*) [ -e "$path" ] || export FILES_SEND_UNCLEAR=1 ;; *) export FILES_SEND_UNCLEAR=1 ;; esac
    done
fi
CHOSEN
        printf 'exec %s "$@"\n' "$(quoted "$own/send")"
    } >"$script"
    chmod 700 "$script"
done
if [ -n "$kept_own" ]; then
    say "Du hast schon eigene Skripte mit dem Namen „$label“; sie bleiben unverändert, dort fehlt „Senden an“:$kept_own" \
        "You have scripts of your own named \"$label\"; they stay as they are, \"Send to\" is missing there:$kept_own"
fi
say "„$label“ steht jetzt im Rechtsklick-Menü (Thunar: „Senden an“; Nautilus und Nemo: „Skripte“)." \
    "\"$label\" is now in the right-click menu (Thunar: \"Send To\"; Nautilus and Nemo: \"Scripts\")."

# ---- the drive ----
if ! command -v gio >/dev/null 2>&1 || [ ! -e "${FILES_GVFS_MOUNTS:-/usr/share/gvfs/mounts}/dav.mount" ]; then
    say 'Für das Laufwerk fehlt „gvfs-backends“ (Debian, Ubuntu: sudo apt install gvfs-backends); danach noch einmal starten.' \
        'The drive needs "gvfs-backends" (Debian, Ubuntu: sudo apt install gvfs-backends); then start this again.'
    exit 0
fi

{
    head_of_helper
    printf 'DRIVE=%s\n' "$(quoted "$drive")"
    cat <<'MOUNT'
[ -n "$key" ] || exit 1
gio info "$DRIVE" >/dev/null 2>&1 && exit 0
printf '%s\n' "$key" | gio mount "$DRIVE" >/dev/null 2>&1
MOUNT
} >"$own/mount"
chmod 700 "$own/mount"

mk "$(dirname "$autostart")"
mk "$(dirname "$marks")"
printf '%s' "$made" >>"$cfg/made-folders"
{
    printf '[Desktop Entry]\nType=Application\nVersion=1.0\nName=%s\nNoDisplay=true\n' "$(t 'Dateien-Laufwerk verbinden' 'Connect the Files drive')"
    printf 'Exec=%s\n' "$(exec_word "$own/mount")"
} >"$autostart"

# the bookmark: only our own line is added or taken away
if [ -f "$marks" ]; then
    if ! awk -v u="$drive" '$1 == u { found = 1 } END { exit !found }' "$marks"; then
        if [ -s "$marks" ] && [ -n "$(tail -c 1 "$marks")" ]; then printf '\n' >>"$marks"; fi
        printf '%s %s\n' "$drive" "$(t 'Dateien' 'Files')" >>"$marks"
    fi
else
    : >"$cfg/bookmarks-made"
    printf '%s %s\n' "$drive" "$(t 'Dateien' 'Files')" >"$marks"
fi

if "$own/mount"; then
    say 'Das Laufwerk „Dateien“ ist verbunden und steht in der Seitenleiste.' 'The drive "Files" is connected and in the side bar.'
else
    say 'Das Laufwerk ließ sich jetzt nicht verbinden. Ein Klick auf „Dateien“ in der Seitenleiste versucht es noch einmal; „Senden an“ geht schon.' \
        'The drive could not be connected now. A click on "Files" in the side bar tries again; "Send to" works already.'
fi
}

main "$@"
