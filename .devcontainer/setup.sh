#!/bin/sh
set -eu
cd "$(dirname "$0")/.."

# A imagem .NET contém apenas o Python mínimo, sem a biblioteca de testes.
if ! python3 -c 'import unittest, urllib.request' 2>/dev/null; then
    sudo apt-get update -qq
    sudo apt-get install -y --no-install-recommends python3
fi

dotnet restore Fiap.Fase4.slnx
npm --prefix tests/frontend ci --no-audit --no-fund
