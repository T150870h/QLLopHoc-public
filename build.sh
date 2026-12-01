#!/usr/bin/env bash
# Biên dịch và đóng gói bộ cài vào dist/LopHoc-<version>/ và dist/LopHoc-<version>.zip
set -euo pipefail
cd "$(dirname "$0")"
VER=0.1.0
OUT=dist/LopHoc-$VER
rm -rf dist publish && mkdir -p "$OUT/GiaoVien" "$OUT/HocSinh"
dotnet test tests/CommonTests -v q
dotnet test tests/LoadTests -v q
pub() { dotnet publish "src/$1/$1.csproj" -c Release -r win-x64 --self-contained true \
  -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true \
  -p:DebugType=none -o "publish/$1"; }
pub StudentAgent
pub TeacherConsole
cp publish/TeacherConsole/LopHoc.Teacher.exe scripts/install-teacher.ps1 scripts/CaiDat-GiaoVien.bat "$OUT/GiaoVien/"
cp publish/StudentAgent/LopHoc.Agent.exe scripts/install-agent.ps1 scripts/uninstall-agent.ps1 \
   scripts/CaiDat-HocSinh.bat scripts/GoCaiDat-HocSinh.bat "$OUT/HocSinh/"
printf '{\r\n  "ClassKey": "doi-ma-lop-nay",\r\n  "Room": "",\r\n  "TeacherHost": ""\r\n}\r\n' > "$OUT/HocSinh/lophoc-agent.json"
printf '{\r\n  "ClassKey": "doi-ma-lop-nay",\r\n  "Room": ""\r\n}\r\n' > "$OUT/GiaoVien/lophoc-teacher.json"
cp README.md "$OUT/HUONG-DAN.md"
(cd dist && zip -qr "LopHoc-$VER.zip" "LopHoc-$VER")
echo "Xong: dist/LopHoc-$VER.zip"
