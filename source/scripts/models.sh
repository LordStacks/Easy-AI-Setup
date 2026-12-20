# Reads Ollama's model folders directly, so models are found even when Ollama is not running.
HEX='[0-9a-f]{64}'
# A folder and a file that are always on Ubuntu's own disk.
SYS=/usr OWN=/etc/passwd
# Windows starts Ubuntu read-only in two cases: its disk is completely full, or it has errors.
# Newer kernels call the second one emergency_ro.
is_readonly() { findmnt -no OPTIONS / | grep -qE '(^|,)(ro|emergency_ro)(,|$)'; }
# Size, used, free, and free for root, in bytes.
room() { stat -f -c '%S %b %f %a' "$1" | awk '{printf "%.0f|%.0f|%.0f|%.0f\n", $1*$2, $1*($2-$3), $1*$4, $1*$3}'; }
# Looks at a disk directly, in a corner that no other program sees. Prints a fingerprint of its user list, then its room.
peek() {
  unshare -m bash -c '
    m=$(mktemp -d /dev/shm/ai-look.XXXXXX) || exit 1
    if mount "$1" "$m" 2>/dev/null || mount -o ro "$1" "$m" 2>/dev/null; then
      stat -c "%s %y %z" "$m/etc/passwd" 2>/dev/null || echo none
      stat -f -c "%S %b %f %a" "$m" | awk "{printf \"%.0f|%.0f|%.0f|%.0f\\n\", \$1*\$2, \$1*(\$2-\$3), \$1*\$4, \$1*\$3}"
      umount "$m"
    fi
    rmdir "$m"' _ "$1" 2>/dev/null
}
# Sets DISK and ROOM. When Ubuntu starts read-only, Windows lays a small stand-in disk in memory over the real one,
# and every usual tool then describes the stand-in. So the real disk is found by its user list.
find_disk() {
  local d mine seen
  DISK=$(findmnt -no SOURCE / | head -n1); ROOM=$(room "$SYS")
  [ ! -b "$DISK" ] || return 0
  DISK=''; ROOM=''; mine=$(stat -c '%s %y %z' "$OWN")
  for d in /dev/sd? /dev/sd??; do
    [ -b "$d" ] || continue
    seen=$(peek "$d"); [ "$(head -n1 <<< "$seen")" = "$mine" ] || continue
    DISK=$d; ROOM=$(tail -n1 <<< "$seen"); return 0
  done
}
# Prints how Ubuntu's disk is doing: "@fs|size|used|free", "@dev|size of the disk itself" and, if so, "@readonly|full or errors".
disk_facts() {
  local left why=errors; find_disk
  [ -z "$ROOM" ] || echo "@fs|${ROOM%|*}"
  [ -z "$DISK" ] || echo "@dev|$(blockdev --getsize64 "$DISK" 2>/dev/null)"
  is_readonly || return 0
  left=${ROOM##*|}; [ -z "$left" ] || [ "$left" -ge 1000000000 ] || why=full
  echo "@readonly|$why"
}
# Where the service keeps its models, if it was told to use another folder.
unit_models() { cat /etc/systemd/system/ollama.service /etc/systemd/system/ollama.service.d/*.conf 2>/dev/null | sed -n 's/^Environment=.*OLLAMA_MODELS=\([^" ]*\).*/\1/p' | tail -n1; }
# Every model folder on this Ubuntu, one per line.
stores() {
  local p m='' d r seen='|'
  p=$(pgrep -xo ollama || true)
  [ -z "$p" ] || m=$(tr '\0' '\n' 2>/dev/null < "/proc/$p/environ" | sed -n 's/^OLLAMA_MODELS=//p')
  for d in "$m" "$(unit_models)" /usr/share/ollama/.ollama/models /root/.ollama/models /home/*/.ollama/models; do
    if [ -z "$d" ] || [ ! -d "$d/blobs" ]; then continue; fi
    r=$(readlink -f "$d"); case "$seen" in *"|$r|"*) continue;; esac
    seen="$seen$r|"; echo "$r"
  done
}
# Newer Ollama versions use manifests-v2, older ones manifests. Both can exist side by side.
lists() { local t; for t in manifests-v2 manifests; do [ ! -d "$1/$t" ] || find "$1/$t" -mindepth 4 -maxdepth 4 \( -type f -o -type l \) ! -name '.*'; done; }
# The folder that holds the most models.
main_store() { local d n best='' most=-1; while IFS= read -r d; do n=$(lists "$d" | wc -l); if [ "$n" -gt "$most" ]; then most=$n; best=$d; fi; done < <(stores); echo "$best"; }
# Builds a folder that every user may read and nobody can change. It has one text file per model, with its real name,
# because Ollama stores the models themselves under code names. "Model files" in it shows Ollama's own folder.
# The private folder around that stays private. All of it is gone after Ubuntu restarts and is made again when asked for.
VIEW=/run/ollama-models
view() {
  local d name size f where; d=$(main_store); [ -n "$d" ] || return 1
  while mountpoint -q "$VIEW/Model files" 2>/dev/null; do umount -l "$VIEW/Model files" || return 1; done
  while mountpoint -q "$VIEW" 2>/dev/null; do umount -l "$VIEW" || return 1; done
  mkdir -p "$VIEW" && mount -t tmpfs -o size=16m,mode=755,nosuid,nodev tmpfs "$VIEW" || return 1
  mkdir "$VIEW/Model files"
  mount --bind "$d" "$VIEW/Model files" && mount -o remount,bind,ro,nosuid,nodev "$VIEW/Model files" || { umount -l "$VIEW/Model files"; umount -l "$VIEW"; return 1; }
  while IFS='|' read -r name size where; do
    f=${name//[^A-Za-z0-9._-]/ }
    printf '%s\r\n' "Model: $name" "Size: ${size:-unknown}" "Biggest file: Model files\\blobs\\$where" "" "Ollama stores models under code names, and parts can be shared between models." "To remove a model, use AI Installer." > "$VIEW/$f${size:+ ($size)}.txt"
  done < <(disk_models files | cut -c2-)
  # Never leave a view that can be written to.
  mount -o remount,ro "$VIEW" || { umount -l "$VIEW/Model files"; umount -l "$VIEW"; return 1; }
  echo "@view|$VIEW"
}
# Prints "~name|size" for each model stored on disk. With "files" also the name of its biggest file.
disk_models() {
  local d f host ns model tag name sum ds more seen='|' rest big
  local -A size
  while IFS= read -r d; do
    size=(); while read -r sum f; do size[$f]=$sum; done < <(find "$d/blobs" -maxdepth 1 -type f -name 'sha256-*' -printf '%s %f\n' | grep -vE -- '-partial')
    while IFS= read -r f; do
      rest=${f#"$d"/manifests*/}; IFS=/ read -r host ns model tag <<< "$rest"; host=${host//%3[Aa]/:}
      case "$host" in registry.ollama.ai|ollama.com) name="$ns/"; [ "$ns" != library ] || name='';; *) name="$host/$ns/";; esac
      name="$name$model:$tag"; case "$seen" in *"|$name|"*) continue;; esac
      ds=$(grep -oE "sha256[:-]$HEX" "$f" 2>/dev/null | tr : - | sort -u || true); [ -n "$ds" ] || continue
      # A model offered in several formats lists one file per format, and that file names the real parts.
      if grep -q '"manifests"' "$f"; then
        more=$(for x in $ds; do [ "${size[$x]:-9999999}" -gt 4000000 ] || grep -aoE "sha256[:-]$HEX" "$d/blobs/$x" || true; done | tr : - | sort -u); ds=$(printf '%s\n%s\n' "$ds" "$more" | sort -u)
      fi
      sum=0; big=''; for x in $ds; do sum=$((sum + ${size[$x]:-0})); [ "${size[$x]:-0}" -le "${size[${big:-none}]:-0}" ] || big=$x; done
      seen="$seen$name|"; echo "~$name|$(human $sum)${1:+|$big}"
    done < <(lists "$d")
  done < <(stores)
}
human() { awk -v b="$1" 'BEGIN{ if (b>=1e9) printf "%.1f GB", b/1e9; else if (b>=1e6) printf "%.0f MB", b/1e6 }'; }
# Prints every file that a stored model needs. Fails if any model's list cannot be read in full,
# because then nobody can tell which files are still needed.
needed() {
  local d=$1 f x; local -a files todo small; local -A keep little
  while IFS= read -r x; do little[$x]=1; done < <(find "$d/blobs" -maxdepth 1 -type f -size -4000k -name 'sha256-*' -printf '%f\n')
  mapfile -t files < <(lists "$d"); [ ${#files[@]} -gt 0 ] || return 1
  for f in "${files[@]}"; do
    [ -r "$f" ] && grep -qE "sha256[:-]$HEX" "$f" || return 1
    [ "$(tr -cd '{' < "$f" | wc -c)" = "$(tr -cd '}' < "$f" | wc -c)" ] || return 1
  done
  mapfile -t todo < <({ grep -ohE "sha256[:-]$HEX" "${files[@]}" | tr : -; sha256sum "${files[@]}" | sed -E 's/^\\?/sha256-/; s/ .*//'; } | sort -u)
  # Small files can themselves name other files, so follow those too.
  while [ ${#todo[@]} -gt 0 ]; do
    small=()
    for x in "${todo[@]}"; do
      [ -z "${keep[$x]:-}" ] || continue
      keep[$x]=1; [ -z "${little[$x]:-}" ] || small+=("$d/blobs/$x")
    done
    todo=(); [ ${#small[@]} -eq 0 ] || mapfile -t todo < <(printf '%s\0' "${small[@]}" | xargs -0 grep -aohE "sha256[:-]$HEX" | tr : - | sort -u)
  done
  printf '%s\n' "${!keep[@]}"
}
# Prints "kind|bytes|path|age in seconds" for files no model uses: "old" for replaced versions, "part" for unfinished downloads.
# Anything from the last hour is left alone, and so is everything while a download is going on.
leftovers() {
  local d keep now name when blocks kind
  now=$(date +%s)
  while IFS= read -r d; do
    [ -z "$(find "$d/blobs" -maxdepth 1 -name 'sha256-*-partial*' -mmin -15 -print -quit)" ] || continue
    keep=$(needed "$d") || continue
    while IFS='|' read -r name when blocks; do
      [ $((now - ${when%.*})) -gt 3600 ] || continue
      if [[ $name =~ ^sha256-$HEX$ ]]; then kind=old; elif [[ $name =~ ^sha256-$HEX-partial(-[0-9]+)?$ ]]; then kind=part; else continue; fi
      echo "$kind|$((blocks * 512))|$d/blobs/$name|$((now - ${when%.*}))"
    done < <(find "$d/blobs" -maxdepth 1 -type f -name 'sha256-*' -printf '%f|%T@|%b\n' | awk -F'|' 'NR==FNR{k[$1]=1;next} !($1 in k)' <(printf '%s\n' "$keep") -)
  done < <(stores)
}
# clean old    removes replaced versions.
# clean stale  also removes unfinished downloads that nobody continued for a day.
# clean all    removes every unfinished download.
clean() {
  local kind bytes path age sum=0 n=0
  while IFS='|' read -r kind bytes path age; do
    [ "$1" = all ] || [ "$kind" = old ] || { [ "$1" = stale ] && [ "$age" -gt 86400 ]; } || continue
    rm -f -- "$path" && { sum=$((sum + bytes)); n=$((n + 1)); }
  done < <(leftovers)
  if [ "$n" -gt 0 ]; then echo "Removed $n leftover files. $(awk -v b="$sum" 'BEGIN{printf "%.1f", b/1e9}') GB is free again."; elif [ "$1" != old ]; then echo "There was nothing to clean up."; fi
}
# drop HEX...   removes what one stopped download left behind. Files that another model uses stay.
drop() {
  local d x f keep sure sum=0
  while IFS= read -r d; do
    sure=1; keep=''; if [ -n "$(lists "$d")" ]; then keep=$(needed "$d") || sure=''; fi
    for x in "$@"; do
      [[ $x =~ ^$HEX$ ]] || continue
      for f in "$d/blobs/sha256-$x"-partial* "$d/blobs/sha256-$x"; do
        [ -f "$f" ] || continue
        if [ "$f" = "$d/blobs/sha256-$x" ]; then [ -n "$sure" ] && ! grep -qx "sha256-$x" <<< "$keep" || continue; fi
        sum=$((sum + $(stat -c '%b' "$f") * 512)); rm -f -- "$f"
      done
    done
  done < <(stores)
  [ "$sum" -lt 1000000 ] || echo "@dropped|$(awk -v b="$sum" 'BEGIN{printf "%.1f", b/1e9}')"
}
answers() { curl -s -o /dev/null --max-time 3 http://127.0.0.1:11434/api/version; }
# Starts Ollama if it is not running, with the folder that holds your models.
up() {
  local d n best='' most=0 home owner
  ! answers || return 0
  command -v ollama >/dev/null 2>&1 || { echo "ERROR: Ollama is not installed in Ubuntu."; return 1; }
  echo "Starting Ollama..."
  while IFS= read -r d; do n=$(lists "$d" | wc -l); if [ "$n" -gt "$most" ]; then most=$n; best=$d; fi; done < <(stores)
  home=$(unit_models); home=$(readlink -f "${home:-/usr/share/ollama/.ollama/models}" || true)
  if [ -z "$best" ] || [ "$best" = "$home" ]; then systemctl start ollama >/dev/null 2>&1 || true; sleep 2; fi
  if ! pgrep -f 'ollama serve' >/dev/null; then
    owner=root; [ -z "$best" ] || owner=$(stat -c %U "$best")
    nohup setsid runuser -u "$owner" -- env OLLAMA_HOST=0.0.0.0:11434 ${best:+OLLAMA_MODELS="$best"} HOME="$(getent passwd "$owner" | cut -d: -f6)" "$(command -v ollama)" serve >/dev/shm/ollama.log 2>&1 </dev/null &
  fi
  for _ in $(seq 1 40); do ! answers || return 0; sleep 1; done
  echo "ERROR: Ollama did not start in Ubuntu."; return 1
}
# Free and total space where the models are, in bytes.
space() { local d; d=$(stores | head -n1); find_disk; [ -b "$(findmnt -no SOURCE / | head -n1)" ] && [ -n "$d" ] && ROOM=$(room "$d"); awk -F'|' '{print $3"|"$1}' <<< "$ROOM"; }
