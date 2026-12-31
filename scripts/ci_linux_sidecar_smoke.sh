#!/usr/bin/env bash
# Disposable CI runners only. Managed hosts deploy through their stack manager.
set -euo pipefail
image="${1:?image required}"
result="$(docker run --rm "$image" --discover)"
python3 -c '
import json,sys
c=json.loads(sys.argv[1])
assert c["operatingSystem"] == "linux", c
assert "libx264" in c["videoEncoders"], c
assert c["vmaf"] == 1, c  # A real CPU VMAF comparison, not merely a filter listing.
assert c["freeScratchBytes"] > 0 and c["maxConcurrency"] == 1, c
# The image carries a software Vulkan driver, which would take days over a film. It must not count as a GPU.
assert c["superResolution"] is None, c
print("Linux image: real software encode, decode fixture and CPU VMAF probes passed")
' "$result"
# A missing engine, model or licence would only show as a worker that is never offered an upscale.
docker run --rm --entrypoint sh "$image" -euc '
  test "$(command -v realcugan-ncnn-vulkan)" = /opt/realcugan/realcugan-ncnn-vulkan
  test "$(command -v realesrgan-ncnn-vulkan)" = /opt/realesrgan/realesrgan-ncnn-vulkan
  for file in /opt/realcugan/models-se/up2x-conservative.param /opt/realcugan/models-pro/up2x-conservative.param \
    /opt/realcugan/models-nose/up2x-no-denoise.param /opt/realesrgan/models/realesrgan-x4plus.param \
    /app/licenses/realcugan/realcugan-ncnn-vulkan-LICENSE /app/licenses/realcugan/Real-CUGAN-models-LICENSE \
    /app/licenses/realesrgan/realesrgan-ncnn-vulkan-LICENSE /app/licenses/realesrgan/Real-ESRGAN-LICENSE; do
    test -s "$file" || { echo "Missing from the image: $file" >&2; exit 1; }
  done
  for engine in realcugan-ncnn-vulkan realesrgan-ncnn-vulkan; do
    libraries="$(ldd "$(command -v "$engine")")"
    if printf "%s\n" "$libraries" | grep -q "not found"; then
      echo "$engine cannot load: $libraries" >&2
      exit 1
    fi
  done
'
echo 'Linux image: both upscaling engines, their models and licences are present, and software Vulkan is not offered'
# An unpaired image must not claim health or wait forever pretending to work.
if docker run --rm "$image" --healthcheck; then
  echo 'Unpaired image incorrectly reported healthy' >&2
  exit 1
fi
# Headless, with no code and no dashboard, it must stop rather than wait for nothing.
if docker run --rm -e OPTIMISARR_WEB_ENABLED=false "$image"; then
  echo 'Headless worker without pairing unexpectedly succeeded' >&2
  exit 1
fi
# With its dashboard (the image default) it waits on its pairing page, still unhealthy.
container="$(docker run -d --rm -p 127.0.0.1::8788 "$image")"
trap 'docker rm -f "$container" >/dev/null 2>&1 || true' EXIT
port="$(docker port "$container" 8788/tcp | head -n1 | sed 's/.*://')"
offered=''
for _ in $(seq 1 90); do
  status="$(curl -fsS "http://127.0.0.1:$port/api/sidecar/status" 2>/dev/null || true)"
  if python3 -c '
import json,sys
s=json.loads(sys.argv[1])
assert s["state"] == "Unpaired" and s["pairing"]["required"], s
' "$status" 2>/dev/null; then offered=1; break; fi
  sleep 2
done
if [ -z "$offered" ]; then
  echo 'Unpaired dashboard never offered pairing' >&2
  docker logs "$container" >&2 || true
  exit 1
fi
curl -fsS "http://127.0.0.1:$port/" | grep -q 'id="app"' || { echo 'Dashboard page was not served' >&2; exit 1; }
sidecar_headers="$(curl -fsSD - -o /dev/null "http://127.0.0.1:$port/")"
printf '%s\n' "$sidecar_headers" | grep -qiE '^x-content-type-options:[[:space:]]*nosniff' || { echo 'Missing X-Content-Type-Options on sidecar dashboard' >&2; exit 1; }
printf '%s\n' "$sidecar_headers" | grep -qiE '^x-frame-options:[[:space:]]*deny' || { echo 'Missing X-Frame-Options on sidecar dashboard' >&2; exit 1; }
printf '%s\n' "$sidecar_headers" | grep -qiE '^referrer-policy:[[:space:]]*no-referrer' || { echo 'Missing Referrer-Policy on sidecar dashboard' >&2; exit 1; }
printf '%s\n' "$sidecar_headers" | grep -qiE '^permissions-policy:' || { echo 'Missing Permissions-Policy on sidecar dashboard' >&2; exit 1; }
printf '%s\n' "$sidecar_headers" | grep -qiE "^content-security-policy:.*script-src 'self'.*frame-ancestors 'none'" || { echo 'Missing expected CSP on sidecar dashboard' >&2; exit 1; }
boot_headers="$(mktemp)"
boot_body="$(curl -fsS -D "$boot_headers" "http://127.0.0.1:$port/theme-boot.js")"
if ! grep -qiE '^content-type:[[:space:]]*(text|application)/javascript' "$boot_headers" \
  || ! printf '%s' "$boot_body" | grep -q 'optimisarr\.colourScheme' \
  || printf '%s' "$boot_body" | grep -qi '<!doctype html'; then
  echo 'Sidecar /theme-boot.js was not served as the JavaScript boot script' >&2
  rm -f "$boot_headers"
  exit 1
fi
rm -f "$boot_headers"
if docker exec "$container" dotnet /app/Optimisarr.Sidecar.Linux.dll --healthcheck; then
  echo 'Worker waiting for pairing incorrectly reported healthy' >&2
  exit 1
fi
echo 'Unpaired image: headless exits, dashboard offers pairing and stays unhealthy'
