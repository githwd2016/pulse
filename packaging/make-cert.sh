#!/usr/bin/env bash
# 生成 pulse T0.2 用的自签名代码签名证书（在 WSL 里用 openssl 执行）。
# 用法: packaging/make-cert.sh [输出目录] [密码] [主题]
# 默认输出到 <仓库>/artifacts/certs，主题 CN=Pulse Dev 必须与 Package.appxmanifest 的 Publisher 一致。
set -euo pipefail

HERE="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
OUT="${1:-$HERE/../artifacts/certs}"
PASS="${2:-pulse-dev}"
SUBJ="${3:-/CN=Pulse Dev}"

mkdir -p "$OUT"

openssl req -x509 -newkey rsa:2048 -nodes \
  -keyout "$OUT/pulse-dev-key.pem" \
  -out "$OUT/pulse-dev-cert.pem" \
  -days 3650 \
  -subj "$SUBJ" \
  -addext "keyUsage=digitalSignature" \
  -addext "extendedKeyUsage=codeSigning" \
  -addext "basicConstraints=critical,CA:FALSE"

openssl pkcs12 -export \
  -out "$OUT/pulse-dev.pfx" \
  -inkey "$OUT/pulse-dev-key.pem" \
  -in "$OUT/pulse-dev-cert.pem" \
  -passout "pass:$PASS"

openssl x509 -in "$OUT/pulse-dev-cert.pem" -outform der -out "$OUT/pulse-dev-cert.cer"

echo "证书已生成到 $OUT:"
echo "  pulse-dev.pfx  （签名用，含私钥，不要提交到仓库）"
echo "  pulse-dev-cert.cer （安装前需要信任的证书）"
echo "  pulse-dev-key.pem / pulse-dev-cert.pem"
