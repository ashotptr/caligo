set -eu
need=$(du -sk /srv/library/music /srv/library/mixtape | awk '{ s += $1 } END { print s }')
have=$(du -sk /backup/music /backup/mixtape 2>/dev/null | awk '{ s += $1 } END { print s + 0 }')
free=$(df -Pk /backup | awk 'NR == 2 { print $4 }')
if [ $((need - have)) -gt "$free" ]; then
    echo "not enough space there: it needs about $(((need - have) / 1048576 + 1)) GB more and has $((free / 1048576)) GB free" >&2
    exit 1
fi
cp -a -u /srv/library/music /srv/library/mixtape /backup/
echo "backed up: $(find /backup/music /backup/mixtape -type f | wc -l) files there, $(find /srv/library/music /srv/library/mixtape -type f | wc -l) in the library"
