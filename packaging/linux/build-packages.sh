#!/usr/bin/env bash
# Crea los paquetes de Linux de GestionCarp:
#   GestionCarp-x86_64.AppImage        portable: un solo archivo, se descarga y se abre
#   gestioncarp_<versión>_amd64.deb    instalador para Ubuntu, Debian, Linux Mint…
#
# Uso:  packaging/linux/build-packages.sh 0.1.60 [carpeta-de-salida]
# Con SIN_APPIMAGE=1 solo se crea el .deb (el AppImage necesita descargar appimagetool).
set -euo pipefail

VERSION="${1:-0.1.0}"
ROOT="$(cd "$(dirname "$0")/../.." && pwd)"
OUT_ARG="${2:-$ROOT/publish-linux}"
mkdir -p "$OUT_ARG"
OUT="$(cd "$OUT_ARG" && pwd)"
WORK="$(mktemp -d)"
trap 'rm -rf "$WORK"' EXIT
HERE="$ROOT/packaging/linux"
ICON="$ROOT/src/GestionCarp.Desktop/Assets/app.png"

echo "▶ Compilando GestionCarp $VERSION para Linux x64…"
dotnet publish "$ROOT/src/GestionCarp.Desktop" -c Release -r linux-x64 --self-contained true \
  -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true \
  -p:DebugType=none -p:Version="$VERSION" -o "$WORK/bin" >/dev/null
BIN="$WORK/bin/GestionCarp"
chmod 755 "$BIN"

# ---------- .deb ----------
echo "▶ Creando el paquete .deb…"
DEB="$WORK/deb"
install -Dm755 "$BIN" "$DEB/usr/lib/gestioncarp/GestionCarp"
mkdir -p "$DEB/usr/bin"
ln -s ../lib/gestioncarp/GestionCarp "$DEB/usr/bin/gestioncarp"
install -Dm644 "$HERE/gestioncarp.desktop" "$DEB/usr/share/applications/gestioncarp.desktop"
install -Dm644 "$ICON" "$DEB/usr/share/icons/hicolor/256x256/apps/gestioncarp.png"
install -Dm644 "$ROOT/LICENSE" "$DEB/usr/share/doc/gestioncarp/copyright"
SIZE_KB=$(du -sk "$DEB/usr" | cut -f1)
mkdir -p "$DEB/DEBIAN"
cat > "$DEB/DEBIAN/control" <<CONTROL
Package: gestioncarp
Version: $VERSION
Section: utils
Priority: optional
Architecture: amd64
Installed-Size: $SIZE_KB
Depends: libc6, libfontconfig1, libx11-6, libice6, libsm6, libicu78 | libicu77 | libicu76 | libicu74 | libicu72 | libicu71 | libicu70 | libicu67 | libicu66, xdg-utils
Suggests: tesseract-ocr, tesseract-ocr-spa, poppler-utils, ffmpeg, libnotify-bin
Maintainer: Raudel Camacho <ArslanMe@users.noreply.github.com>
Homepage: https://github.com/ArslanMe/GestionCarp
Description: Explora, busca, renombra y organiza tus carpetas
 GestionCarp muestra qué ocupa cada carpeta, exporta su estructura,
 renombra archivos por lotes (series, subtítulos, metadatos) y busca
 al instante entre todos tus archivos, al estilo de Everything.
CONTROL
dpkg-deb --build --root-owner-group "$DEB" "$OUT/gestioncarp_${VERSION}_amd64.deb" >/dev/null

# ---------- AppImage ----------
if [ "${SIN_APPIMAGE:-0}" != "1" ]; then
  echo "▶ Creando el AppImage…"
  APP="$WORK/GestionCarp.AppDir"
  install -Dm755 "$BIN" "$APP/usr/bin/GestionCarp"
  install -Dm644 "$HERE/gestioncarp.desktop" "$APP/gestioncarp.desktop"
  sed -i 's/^Exec=gestioncarp %F/Exec=GestionCarp %F/' "$APP/gestioncarp.desktop"
  install -Dm644 "$ICON" "$APP/gestioncarp.png"
  install -Dm644 "$ICON" "$APP/usr/share/icons/hicolor/256x256/apps/gestioncarp.png"
  printf '#!/bin/sh\nHERE="$(dirname "$(readlink -f "$0")")"\nexec "$HERE/usr/bin/GestionCarp" "$@"\n' > "$APP/AppRun"
  chmod 755 "$APP/AppRun"

  TOOL="${APPIMAGETOOL:-$WORK/appimagetool}"
  if [ ! -x "$TOOL" ]; then
    curl -fsSL -o "$TOOL" https://github.com/AppImage/appimagetool/releases/download/continuous/appimagetool-x86_64.AppImage
    chmod 755 "$TOOL"
  fi
  # Sin FUSE (contenedores, GitHub Actions) la herramienta se ejecuta extrayéndose a sí misma.
  ARCH=x86_64 APPIMAGE_EXTRACT_AND_RUN=1 "$TOOL" --no-appstream "$APP" "$OUT/GestionCarp-x86_64.AppImage"
fi

echo "✔ Listo en $OUT:"
ls -la "$OUT"
