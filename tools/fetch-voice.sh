#!/bin/sh
# 下載無線電語音用的神經網路語音模型（Piper libritts_r medium，904 個說話者，資料 CC BY 4.0）。
# 放在 repo 根目錄的 voices/（不進 git、不在 Godot 的 res:// 裡）。沒有這個模型時遊戲改用系統語音。
set -eu
cd "$(dirname "$0")/.."
name=vits-piper-en_US-libritts_r-medium
if [ -f "voices/$name/en_US-libritts_r-medium.onnx" ]; then
  echo "voices/$name already present"
  exit 0
fi
mkdir -p voices
tmp=$(mktemp -d)
curl -fSL -o "$tmp/m.tar.bz2" "https://github.com/k2-fsa/sherpa-onnx/releases/download/tts-models/$name.tar.bz2"
tar xjf "$tmp/m.tar.bz2" -C voices
rm -rf "$tmp"
echo "installed voices/$name"
