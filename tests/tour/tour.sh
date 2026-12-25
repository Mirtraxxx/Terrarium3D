#!/bin/bash
# Photographs a generated world without the game. From anywhere, in Git Bash:
#   bash tests/tour/tour.sh out [place | place@x,y,z,yaw,pitch ...]     SEED=77 picks the world
# Pictures and sheets go to tests/shots/<out>; "tour <place>-a ... cam" lines give the spots.
cd "$(dirname "$0")" || exit 1
seed=${SEED:-77}; out=../shots/$1; world=../shots/worlds/$seed.bin; shift
export PATH="/d/SteamLibrary/steamapps/common/tModLoader/Libraries/Native/Windows:$PATH"
"$USERPROFILE/.dotnet/dotnet" build -c Release Tour.csproj </dev/null 2>&1 | grep -E " error " | sort -u | head
mkdir -p "$out" ../shots/worlds; exe=bin/Release/net8.0/Tour.exe
[ -f "$world" ] || timeout 110 $exe gen "$seed" "$(cygpath -w "$PWD/$world")" </dev/null 2>&1 | tail -1
timeout 110 $exe "$(cygpath -w "$PWD/$out")" "$(cygpath -w "$PWD/$world")" "$@" </dev/null 2>&1 | grep -E "^tour|xception|^   at" | head -60
