# Sourced by pse.sh. A list of everything inside our images (SBOM), and known vulnerabilities in it. The scanners only see files, never Docker itself.
syft=anchore/syft:v1.58.0@sha256:1be4f32a53fdf0e20751603b88a26853044648089a017cc5cad7f5778a9fda03
grype=anchore/grype:v0.124.0@sha256:4a04a5aa499cf7b31034a7a64adc098d642ab35b76535db878503dfacf8e9a77
folder=out/scan; mkdir -p "$folder/images" "$folder/sbom"
here=$(pwd -W 2>/dev/null || pwd)
user="${PSE_USER:-0:0}"
docker pull -q "$syft" >/dev/null & docker pull -q "$grype" >/dev/null & wait

# The scanner unpacks into /tmp, where an ordinary user may not write in its image.
list() { docker run --rm --network none --user "$user" -e HOME=/tmp --tmpfs /tmp:mode=1777 "$@"; }
for app in api worker tools provider; do
  ( docker save "pse-$app" -o "$folder/images/$app.tar"
    list -v "$here/$folder:/scan" "$syft" -q "docker-archive:/scan/images/$app.tar" --source-name "pse-$app" -o "spdx-json=/scan/sbom/$app.spdx.json" || echo "Listing the contents of $app failed with $?"
    rm -f "$folder/images/$app.tar" ) &
done
# The console is bundled, so an image no longer shows what it was made of. Its lock file does.
list -v "$here/web/package-lock.json:/web/package-lock.json:ro" -v "$here/$folder:/scan" "$syft" -q dir:/web --source-name pse-console -o "spdx-json=/scan/sbom/console.spdx.json" &
wait

# Fails on what is serious and has a fix. The rest is printed, because knowing is the point.
# The database of known vulnerabilities is a few gigabytes. It stays in a volume of its own: docker volume rm pse-grype
check() { docker run --rm -e HOME=/tmp -e GRYPE_DB_CACHE_DIR=/db -v pse-grype:/db -v "$here/$folder:/scan:ro" "$grype" "$@"; }
check db update >/dev/null
result=0
for part in api worker tools provider console; do
  [ -s "$folder/sbom/$part.spdx.json" ] || { echo "No list of contents for $part"; exit 1; }
  echo "== $part: $(grep -o '"SPDXID": *"SPDXRef-Package' "$folder/sbom/$part.spdx.json" | wc -l) packages"
  check -q "sbom:/scan/sbom/$part.spdx.json" --fail-on high --only-fixed --show-suppressed=false || result=1
done
echo "Contents of each image: $folder/sbom"
[ "$result" = 0 ] || { echo "FAILED: a serious vulnerability has a fix that is not used yet"; exit 1; }
