# Third-party notices

This repository does not commit model weights or Python runtime binaries. Optional local/portable builds download them separately.

## Runtime libraries

- **Go standard library** — BSD-3-Clause. https://go.dev/LICENSE
- **Python (CPython 3.12)** — Python Software Foundation License. Installed from `python.org` when using `scripts/setup-windows.ps1`; its `LICENSE.txt` is included in `runtime/python` / portable `runtime/python`. https://www.python.org
- **CTranslate2** (pinned `4.4.0`) — MIT License. https://github.com/OpenNMT/CTranslate2
- **SentencePiece** (`sentencepiece==0.2.3`) — Apache License 2.0. https://github.com/google/sentencepiece
- **psutil** (`7.2.2`) — BSD-3-Clause. https://github.com/giampaolo/psutil
- **setuptools** (`80.9.0`, required by CTranslate2 4.4.0's `pkg_resources` import) — MIT License. https://github.com/pypa/setuptools

## Translation models (downloaded by pinned revision and SHA-256)

- **English → Chinese**: `Zoowr/opus-mt-en-zh-ct2-int8` at revision `ab1bacf09e2b2666025328d0dbf109503df2cf95`.
  - Quantized CTranslate2 int8 edition of `Helsinki-NLP/opus-mt-en-zh` (Marian/OPUS-MT).
  - Repository license file identifies **Apache-2.0** (bundled `LICENSE` file is downloaded and verified by SHA-256).

- **Japanese → Chinese**: `guxiangzhuier/opus-mt-ja-zh-ct2-int8` at revision `095091cc2a8642db847f8d20359a68ead0723cf6`.
  - Community fine-tuned OPUS-MT CTranslate2 int8 model. Its model page declares **MIT**.
  - Provenance limitation: the model card does not fully document the base checkpoint or training corpus. It is a community candidate with locally verified inference quality on sample sentences, **not** an officially market-proven upstream model. Users deploying in commercial or high-stakes contexts are responsible for license-chain review and domain evaluation.
