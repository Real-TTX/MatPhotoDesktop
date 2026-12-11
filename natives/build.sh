#!/usr/bin/env bash
# Builds MatPhoto's video natives of one RID from the exact source tarballs: a minimal LGPL FFmpeg (avcodec, avformat, avutil,
# avfilter with five filters, swscale, swresample, zlib static) and OpenAL Soft, as shared libraries under their soname.
# Run by .github/workflows/video-natives.yml (never needed locally: scripts/video-natives.sh fetches the published zips).
#
#   natives/build.sh <rid> <sources folder> <stage folder>
#     rid      win-x64 (on Ubuntu with mingw-w64), osx-x64 or osx-arm64 (on macOS; x86_64 or arm64, native or cross)
#     sources  the folder with ffmpeg-<v>.tar.xz, openal-soft-<v>.tar.gz, zlib-<v>.tar.gz and sources.env (the sources job)
#     stage    gets <rid>/ with the libraries, LICENSES/ and BUILD.txt, and build-<rid>.json for the release
#
# Environment: FFMPEG_VERSION, OPENAL_TAG, ZLIB_VERSION, MACOS_MIN (the workflow's env).
set -euo pipefail

rid=$1
sources=$(cd "$2" && pwd)
mkdir -p "$3"
stage_root=$(cd "$3" && pwd)
root=$(cd "$(dirname "$0")/.." && pwd)
work=${RUNNER_TEMP:-/tmp}/video-natives/$rid
rm -rf "$work"
mkdir -p "$work"
stage=$stage_root/$rid
rm -rf "$stage"
mkdir -p "$stage/LICENSES"

: "${FFMPEG_VERSION:?}" "${OPENAL_TAG:?}" "${ZLIB_VERSION:?}"
macos_min=${MACOS_MIN:-13.0}

case "$rid" in
  win-x64)   os=windows; jobs=$(nproc) ;;
  osx-x64)   os=macos; arch=x86_64; jobs=$(sysctl -n hw.ncpu) ;;
  osx-arm64) os=macos; arch=arm64;  jobs=$(sysctl -n hw.ncpu) ;;
  *) echo "unknown rid: $rid" >&2; exit 2 ;;
esac

tar -xJf "$sources/ffmpeg-$FFMPEG_VERSION.tar.xz" -C "$work"
tar -xzf "$sources/openal-soft-$OPENAL_TAG.tar.gz" -C "$work"
tar -xzf "$sources/zlib-$ZLIB_VERSION.tar.gz" -C "$work"
ffsrc=$work/ffmpeg-$FFMPEG_VERSION
alsrc=$work/openal-soft-$OPENAL_TAG
zsrc=$work/zlib-$ZLIB_VERSION
deps=$work/deps          # static zlib
ffout=$work/ffmpeg-install
alout=$work/openal-install
mkdir -p "$deps/include" "$deps/lib"

# ---------------------------------------------------------------------------------------------------------------- zlib (static)
echo "::group::zlib $ZLIB_VERSION"
if [ "$os" = windows ]; then
  make -C "$zsrc" -f win32/Makefile.gcc PREFIX=x86_64-w64-mingw32- -j"$jobs" libz.a
  cp "$zsrc/zlib.h" "$zsrc/zconf.h" "$deps/include/"
  cp "$zsrc/libz.a" "$deps/lib/"
else
  (cd "$zsrc" && CC="clang -arch $arch" CFLAGS="-O2 -fPIC -mmacosx-version-min=$macos_min" ./configure --static --prefix="$deps" \
    && make -j"$jobs" libz.a && make install)
  rm -f "$deps"/lib/libz*.dylib
fi
echo "::endgroup::"

# ---------------------------------------------------------------------------------------------------------------- FFmpeg
# The common configure line of the spec (§4.1) with the amendments: no --disable-postproc (gone since FFmpeg 8), zlib static,
# avfilter limited to buffer,buffersink,format,bwdif,scale (deinterlacing), the extra pcm decoders. --disable-autodetect also
# switches off the threads, so each platform enables its own.
common=(
  --disable-everything --disable-autodetect --disable-programs --disable-doc --disable-network --disable-debug
  --disable-avdevice --disable-static --enable-shared --enable-pic
  --disable-gpl --disable-nonfree --enable-swscale --enable-swresample --enable-zlib
  --enable-avfilter --enable-filter=buffer,buffersink,format,bwdif,scale
  --enable-protocol=file
  --enable-demuxer=mov,avi,matroska,asf,mpegts,mpegps
  --enable-muxer=mov,mp4,ipod,tgp,avi,matroska,webm
  --enable-decoder=h263,h263p,h264,hevc,mpeg4,msmpeg4v1,msmpeg4v2,msmpeg4v3,wmv1,wmv2,wmv3,vc1,mjpeg,mpeg1video,mpeg2video,vp8,vp9,prores,dvvideo
  --enable-decoder=amrnb,amrwb,aac,aac_latm,mp2,mp3,ac3,eac3,wmav1,wmav2,opus,vorbis,flac,alac,qcelp
  --enable-decoder=pcm_u8,pcm_s8,pcm_s16le,pcm_s16be,pcm_s24le,pcm_s24be,pcm_s32le,pcm_s32be,pcm_f32le,pcm_f32be,pcm_alaw,pcm_mulaw
  --enable-decoder=adpcm_ima_qt,adpcm_ima_wav,adpcm_ms
  --enable-encoder=aac,mjpeg,pcm_s16le,pcm_u8
  --enable-parser=h263,h264,hevc,mpeg4video,mpegvideo,mjpeg,vc1,vp8,vp9,aac,aac_latm,ac3,mpegaudio,opus,vorbis,flac
  --enable-bsf=h264_mp4toannexb,hevc_mp4toannexb,aac_adtstoasc,extract_extradata,vp9_superframe,vp9_superframe_split,mpeg4_unpack_bframes,null
)
if [ "$os" = windows ]; then
  platform=(
    --target-os=mingw32 --arch=x86_64 --cross-prefix=x86_64-w64-mingw32- --enable-cross-compile
    --enable-w32threads --enable-mediafoundation --enable-d3d11va
    --enable-encoder=h264_mf --enable-hwaccel=h264_d3d11va,hevc_d3d11va,h264_d3d11va2,hevc_d3d11va2
    --extra-cflags="-I$deps/include" --extra-ldflags="-L$deps/lib -static-libgcc"
  )
else
  platform=(
    --arch="$arch" --cc="clang -arch $arch" --objcc="clang -arch $arch" --dep-cc="clang -arch $arch"
    --enable-pthreads --enable-videotoolbox --enable-audiotoolbox
    --enable-encoder=h264_videotoolbox,aac_at --enable-hwaccel=h264_videotoolbox,hevc_videotoolbox
    --install-name-dir=@rpath
    --extra-cflags="-mmacosx-version-min=$macos_min -I$deps/include"
    --extra-ldflags="-mmacosx-version-min=$macos_min -Wl,-rpath,@loader_path -L$deps/lib"
  )
  if [ "$arch" != "$(uname -m)" ]; then platform+=(--enable-cross-compile --target-os=darwin); fi
fi

echo "::group::FFmpeg $FFMPEG_VERSION configure"
mkdir -p "$work/ffmpeg-build"
cd "$work/ffmpeg-build"
export PKG_CONFIG_LIBDIR="$deps/lib/pkgconfig" PKG_CONFIG_PATH=""
"$ffsrc/configure" --prefix="$ffout" "${common[@]}" "${platform[@]}" 2>&1 | tee "$work/ffmpeg-configure.log"
echo "::endgroup::"

# A name that matches no component is a typo the build would otherwise ignore.
if grep -n "did not match anything" "$work/ffmpeg-configure.log"; then
  echo "::error::an --enable option of the configure line matched nothing"; exit 1
fi
# The licence: LGPL 2.1 or later, nothing GPL, nonfree or version 3.
grep -q '^#define FFMPEG_LICENSE "LGPL version 2.1 or later"$' config.h || { grep FFMPEG_LICENSE config.h; echo "::error::not LGPL 2.1+"; exit 1; }
for flag in CONFIG_GPL CONFIG_NONFREE CONFIG_VERSION3; do
  grep -q "^#define $flag 0$" config.h || { echo "::error::$flag is not 0"; exit 1; }
done
for flag in CONFIG_ZLIB HAVE_THREADS CONFIG_BWDIF_FILTER CONFIG_SCALE_FILTER CONFIG_AMRNB_DECODER; do
  grep -q "^#define $flag 1$" config.h config_components.h 2>/dev/null || { echo "::error::$flag is not 1"; exit 1; }
done
grep '#define FFMPEG_LICENSE\|#define CONFIG_GPL \|#define CONFIG_NONFREE \|#define CONFIG_VERSION3 ' config.h

echo "::group::FFmpeg $FFMPEG_VERSION build"
make -j"$jobs"
make install
echo "::endgroup::"
ffmpeg_configure=$(sed -n 's/^#define FFMPEG_CONFIGURATION "\(.*\)"$/\1/p' config.h)

# ---------------------------------------------------------------------------------------------------------------- OpenAL Soft
openal_common=(
  -DCMAKE_BUILD_TYPE=Release -DLIBTYPE=SHARED
  -DALSOFT_UTILS=OFF -DALSOFT_EXAMPLES=OFF -DALSOFT_TESTS=OFF -DALSOFT_INSTALL_CONFIG=OFF -DALSOFT_INSTALL_HRTF_DATA=OFF
  -DALSOFT_INSTALL_AMBDEC_PRESETS=OFF -DALSOFT_INSTALL_EXAMPLES=OFF -DALSOFT_INSTALL_UTILS=OFF -DALSOFT_UPDATE_BUILD_VERSION=OFF
  -DALSOFT_ENABLE_MODULES=OFF -DALSOFT_BACKEND_PIPEWIRE=OFF -DALSOFT_BACKEND_PULSEAUDIO=OFF -DALSOFT_BACKEND_JACK=OFF
  -DALSOFT_BACKEND_PORTAUDIO=OFF -DALSOFT_BACKEND_SDL2=OFF -DALSOFT_BACKEND_SDL3=OFF
)
if [ "$os" = windows ]; then
  cat > "$work/mingw.cmake" <<EOF
set(CMAKE_SYSTEM_NAME Windows)
set(CMAKE_SYSTEM_PROCESSOR x86_64)
set(CMAKE_C_COMPILER x86_64-w64-mingw32-gcc-posix)
set(CMAKE_CXX_COMPILER x86_64-w64-mingw32-g++-posix)
set(CMAKE_RC_COMPILER x86_64-w64-mingw32-windres)
set(CMAKE_FIND_ROOT_PATH /usr/x86_64-w64-mingw32)
set(CMAKE_FIND_ROOT_PATH_MODE_PROGRAM NEVER)
set(CMAKE_FIND_ROOT_PATH_MODE_LIBRARY ONLY)
set(CMAKE_FIND_ROOT_PATH_MODE_INCLUDE ONLY)
set(CMAKE_FIND_ROOT_PATH_MODE_PACKAGE ONLY)
EOF
  # libgcc, libstdc++ and winpthread static: the DLL imports only system DLLs.
  openal_platform=(
    -DCMAKE_TOOLCHAIN_FILE="$work/mingw.cmake" -DALSOFT_STATIC_LIBGCC=ON -DALSOFT_STATIC_STDCXX=ON -DALSOFT_STATIC_WINPTHREAD=ON
    -DALSOFT_REQUIRE_WASAPI=ON -DALSOFT_BUILD_IMPORT_LIB=OFF
  )
else
  openal_platform=(
    -DCMAKE_OSX_ARCHITECTURES="$arch" -DCMAKE_OSX_DEPLOYMENT_TARGET="$macos_min" -DCMAKE_INSTALL_NAME_DIR=@rpath
    -DCMAKE_INSTALL_RPATH=@loader_path -DALSOFT_REQUIRE_COREAUDIO=ON
  )
fi

echo "::group::OpenAL Soft $OPENAL_TAG"
export PKG_CONFIG_LIBDIR="$deps/lib/pkgconfig" PKG_CONFIG_PATH=""
cmake -S "$alsrc" -B "$work/openal-build" -DCMAKE_INSTALL_PREFIX="$alout" "${openal_common[@]}" "${openal_platform[@]}"
cmake --build "$work/openal-build" --parallel "$jobs"
cmake --install "$work/openal-build"
echo "::endgroup::"
openal_cmake="${openal_common[*]} ${openal_platform[*]}"
openal_cmake=${openal_cmake//$work\//}

# ---------------------------------------------------------------------------------------------------------------- stage
if [ "$os" = windows ]; then
  libs=(avcodec-63.dll avformat-63.dll avutil-61.dll avfilter-12.dll swscale-10.dll swresample-7.dll OpenAL32.dll)
  for lib in "${libs[@]:0:6}"; do cp "$ffout/bin/$lib" "$stage/"; done
  cp "$alout/bin/OpenAL32.dll" "$stage/"
  x86_64-w64-mingw32-strip --strip-unneeded "$stage"/*.dll
  compiler=$(x86_64-w64-mingw32-gcc --version | head -n1)
else
  libs=(libavcodec.63.dylib libavformat.63.dylib libavutil.61.dylib libavfilter.12.dylib libswscale.10.dylib libswresample.7.dylib libopenal.1.dylib)
  for lib in "${libs[@]:0:6}"; do cp -L "$ffout/lib/$lib" "$stage/"; done
  cp -L "$alout/lib/libopenal.1.dylib" "$stage/"
  strip -x "$stage"/*.dylib
  # strip breaks the linker's ad-hoc signature; arm64 loads only signed code.
  for lib in "$stage"/*.dylib; do codesign --force --sign - "$lib"; done
  compiler=$(clang --version | head -n1)
fi

# The licence texts (committed in natives/LICENSES; the ones from the sources must be the same text as in these tarballs).
cp "$root"/natives/LICENSES/* "$stage/LICENSES/"
cmp "$ffsrc/COPYING.LGPLv2.1" "$stage/LICENSES/FFmpeg-COPYING.LGPLv2.1"
cmp "$ffsrc/LICENSE.md" "$stage/LICENSES/FFmpeg-LICENSE.md"
cmp "$alsrc/COPYING" "$stage/LICENSES/OpenAL-Soft-COPYING"
cmp "$alsrc/LICENSE-pffft" "$stage/LICENSES/pffft-LICENSE"
cmp "$alsrc"/fmt-*/LICENSE "$stage/LICENSES/fmt-LICENSE"
cmp "$alsrc/gsl/LICENSE" "$stage/LICENSES/gsl-LICENSE"
cmp "$zsrc/LICENSE" "$stage/LICENSES/zlib-LICENSE"

# shellcheck disable=SC1091
. "$sources/sources.env"
cat > "$stage/BUILD.txt" <<EOF
MatPhoto video natives ($rid), built by .github/workflows/video-natives.yml of ${GITHUB_REPOSITORY:-Real-TTX/MatPhotoDesktop}
run ${GITHUB_RUN_NUMBER:-local} (${GITHUB_SHA:-local}), $(date -u +%Y-%m-%d)

FFmpeg $FFMPEG_TAG (commit $FFMPEG_COMMIT), LGPL version 2.1 or later, unmodified source ffmpeg-$FFMPEG_VERSION.tar.xz
  configure $ffmpeg_configure
OpenAL Soft $OPENAL_TAG (commit $OPENAL_COMMIT), LGPL version 2 or later, unmodified source openal-soft-$OPENAL_TAG.tar.gz
  cmake $openal_cmake
zlib $ZLIB_VERSION (static, in avcodec/avformat), zlib licence
compiler: $compiler

The exact source tarballs are attached to the same GitHub release as this zip. Each library is a separate shared library
and can be replaced by a compatible build (MatPhoto: MATPHOTO_VIDEO_LIBS=<folder> or <data>/video-libs/).
EOF

files_json=$(for lib in "${libs[@]}"; do printf '"%s":%s\n' "$lib" "$(wc -c < "$stage/$lib" | tr -d ' ')"; done | paste -sd, -)
unzipped=$(find "$stage" -type f -exec cat {} + | wc -c | tr -d ' ')
jq -n --arg rid "$rid" --arg configure "$ffmpeg_configure" --arg cmake "$openal_cmake" --arg compiler "$compiler" \
  --argjson files "{$files_json}" --argjson unzipped "$unzipped" \
  '{rid: $rid, ffmpegConfigure: $configure, openalCmake: $cmake, compiler: $compiler, files: $files, unzippedBytes: $unzipped}' \
  > "$stage_root/build-$rid.json"
cat "$stage_root/build-$rid.json"
ls -la "$stage"
