# CaseSnap Offline E5 Model Bundle

CaseSnap uses `intfloat/multilingual-e5-small` pinned to HuggingFace revision `614241f622f53c4eeff9890bdc4f31cfecc418b3` (quantized `qint8` ONNX + SentencePiece `tokenizer.json`, 384-dim L2-normalized vectors).

## Pinned Artifacts

| Local file (under `<dataRoot>/models/`) | HuggingFace path | Size (bytes) | SHA-256 |
|---|---|---:|---|
| `model_qint8_avx512_vnni.onnx` | `onnx/model_qint8_avx512_vnni.onnx` | `118346824` | `dd476dd0c2514e9b9be83aeb3853fac0763e0bdf4a71645407587d77c48a2d88` |
| `tokenizer.json` | `onnx/tokenizer.json` | `17082730` | `0b44a9d7b51c3c62626640cda0e2c2f70fdacdc25bbbd68038369d14ebdf4c39` |
| `config.json` | `onnx/config.json` | `653` | `bbb7c1333fc4b3e27fbc9cd5d2070aabcc1d4dfb99917c3633e772f97545a6b6` |

Base URL: `https://huggingface.co/intfloat/multilingual-e5-small/resolve/614241f622f53c4eeff9890bdc4f31cfecc418b3/`

## 1. Export Bundle on an Online Machine

```powershell
# Exports from an existing CaseSnap data root (or downloads directly if absent) and verifies SHA-256:
powershell -File scripts/model-bundle.ps1 -Mode export -SourceDataRoot artifacts/model-smoke -OutputDir ./e5-offline-bundle
```

Transfer the `e5-offline-bundle` folder (approx. 129 MB) to the offline machine.

## 2. Install Bundle on an Offline Machine

Default `<dataRoot>` by OS (or override via `CaseSnap__DataDirectory`):
- Windows: `%LOCALAPPDATA%\casesnap-mcp`
- macOS: `~/Library/Application Support/casesnap-mcp`
- Linux: `${XDG_DATA_HOME:-~/.local/share}/casesnap-mcp`

```powershell
# Verifies every SHA-256 and installs atomically into <TargetDataRoot>/models/:
powershell -File scripts/model-bundle.ps1 -Mode install -BundleDir ./e5-offline-bundle -TargetDataRoot "$env:LOCALAPPDATA\casesnap-mcp"
```

On macOS/Linux without PowerShell, verify checksums (`sha256sum -c SHA256SUMS.txt` or `shasum -a 256 -c SHA256SUMS.txt`) and copy `model_qint8_avx512_vnni.onnx`, `tokenizer.json`, `config.json`, and `metadata.json` into `<dataRoot>/models/`.

Once installed, `E5Model.Available` returns `true` immediately, and calling `E5Model.InstallAsync(dataRoot)` reuses the verified local cache with zero network calls and runs the 384-dim vector smoke check.
