# NAME and PARTS are set above by the app. PARTS has one line per file: size|sha256|address|file name.
# Some Hugging Face models come in several files, which Ollama does not download by itself. It can use them once they
# are in its folder. So this puts them there, checks every file, and tells Ollama that together they are one model.
set -o pipefail
fail() { printf '{"error":"%s"}\n' "$1"; exit 1; }
up || fail "Ollama did not start in Ubuntu."
api=http://127.0.0.1:11434/api
# Find the folder that the running Ollama really uses, by handing it one tiny file.
mark="ai-installer $$ $(date +%s%N)"; id=$(printf '%s' "$mark" | sha256sum | cut -d' ' -f1)
printf '%s' "$mark" | curl -sS -o /dev/null --max-time 30 -X POST --data-binary @- "$api/blobs/sha256:$id" || fail "Ollama did not accept a test file."
store=''; while IFS= read -r d; do if [ -f "$d/blobs/sha256-$id" ]; then store=$d; rm -f "$d/blobs/sha256-$id"; fi; done < <({ stores; tr '\0' '\n' 2>/dev/null < "/proc/$(pgrep -xo ollama)/environ" | sed -n 's|^HOME=\(.*\)|\1/.ollama/models|p'; } | sort -u)
[ -n "$store" ] || fail "The folder where Ollama keeps its models was not found."
owner=$(stat -c %u:%g "$store/blobs")
tell() { printf '{"status":"pulling","digest":"sha256:%s","total":%s,"completed":%s}\n' "$2" "$1" "$3"; }
have() { local f=$store/blobs/sha256-$1; [ -f "$f" ] || f=$f-partial; stat -c %s "$f" 2>/dev/null || echo 0; }
# Name every file first, so the app knows the full size before it starts.
while IFS='|' read -r size sha url name; do [ -z "$sha" ] || tell "$size" "$sha" "$(have "$sha")"; done <<< "$PARTS"
while IFS='|' read -r size sha url name; do
  [ -n "$sha" ] || continue
  f=$store/blobs/sha256-$sha; [ ! -f "$f" ] || continue
  if [ "$(have "$sha")" -gt "$size" ]; then rm -f "$f-partial"; fi
  if [ "$(have "$sha")" -lt "$size" ]; then
    curl -fsSL --connect-timeout 20 -C - -o "$f-partial" "$url" 2>/dev/shm/ai-split.err & get=$!
    while kill -0 $get 2>/dev/null; do sleep 1; tell "$size" "$sha" "$(have "$sha")"; done
    wait $get; code=$?
    if [ $code != 0 ]; then
      case "$(cat /dev/shm/ai-split.err)" in *' 401'*|*' 403'*) fail "Access denied by Hugging Face.";; *' 404'*) fail "The file was not found on Hugging Face.";; esac
      fail "connection to Hugging Face lost (code $code)"
    fi
  fi
  [ "$(have "$sha")" = "$size" ] || fail "connection to Hugging Face lost"
done <<< "$PARTS"
files=''
while IFS='|' read -r size sha url name; do
  [ -n "$sha" ] || continue
  f=$store/blobs/sha256-$sha
  if [ ! -f "$f" ]; then
    printf '{"status":"verifying %s"}\n' "$name"
    if [ "$(sha256sum < "$f-partial" | cut -d' ' -f1)" != "$sha" ]; then rm -f "$f-partial"; fail "A downloaded file was damaged and has been deleted."; fi
    chown "$owner" "$f-partial"; chmod 644 "$f-partial"; mv "$f-partial" "$f"
  fi
  files="$files${files:+,}\"$name\":\"sha256:$sha\""
done <<< "$PARTS"
echo '{"status":"putting the parts together"}'
curl -sSN "$api/create" -d "{\"model\":\"$NAME\",\"files\":{$files}}"
