# Dict · 轻量离线日英中翻译

一个面向**桌面本地使用**和**多人服务端部署**双场景的离线机器翻译工具：

- **语言方向**：日语 → 中文直译、英语 → 中文直译（不是先翻成英文再中转）。
- **无大模型、无云端审核 API**：使用传统的神经机器翻译（NMT）编码器-解码器模型，经 CTranslate2 `int8` 量化在 CPU 本地运行。模型权重在磁盘，推理时加载进内存，输入文本不离开运行机器。
- **桌面客户端、不开终端**：桌面快捷方式指向轻量 `DictClient.exe`，打开无地址栏的独立应用窗口并配专属图标；**关闭客户端窗口即自动停止 Go 与 Python 推理服务**。底层服务仍是单文件 `dict.exe`，也可用于纯 HTTP 服务端部署。
- **服务端多人使用**：同一个 Go 二进制作为无状态 HTTP 网关，支持远程推理 Worker 池路由、API Key 鉴权、按 IP 限流、并发上限、文本长度上限、超时与微批推理。
- **不依赖 cgo / gcc**：Go 侧全部使用标准库；CTranslate2 原生推理放在独立的 Python 3.12 常驻 Worker 中，通过本地回环 HTTP 或内网 HTTP 通信。

---

## 1. 架构

### 桌面客户端模式（推荐，关窗即退出）

桌面快捷方式指向的是 `DictClient.exe`（一个极小的 C# WinExe 宿主，使用 Windows 自带 .NET Framework 编译，无需第三方框架），而不是裸后台服务：

1. 客户端拉起 `dict.exe`（`-open-browser=false`）作为受管子进程，并在系统 **Job Object**（`KILL_ON_JOB_CLOSE`）中挂起后再启动它，确保 Python 推理子进程也属于该 Job。
2. 后端健康后，客户端用本机 Edge 的 `--app=` Web App 模式打开一个没有地址栏/标签栏的独立窗口（使用专属 profile，图标为内嵌 favicon，不与日常浏览器标签混在一起）。客户端按 `EnumWindows` 找到属于该专属 profile 的真实窗口句柄（HWND），不会把 Chromium 的临时启动器退出误判成关窗。
3. 用户点窗口 **X**、按 **Alt+F4** 或直接点网页里的 **“退出服务”**：
   - 关窗 / Alt+F4：客户端检测到窗口销毁，请求 `/api/v1/local/shutdown` 让 Go 优雅关闭 Python Worker，然后回收剩余子进程并退出；
   - 网页“退出服务”：Go 关闭后客户端检测到后端退出，随之关闭应用窗口并退出。
4. 即使客户端宿主被强制结束（如任务管理器结束进程），Windows 关闭 Job 句柄也会杀掉整个服务 Job，**不会留下后台 Go 或 Python 推理进程**；若专属浏览器窗口有残留，下次启动客户端时会按专属 profile 自动清理。
5. 再次双击快捷方式如果客户端已运行，只会把已有窗口提到前台，不会重复起服务。

如果只想跑纯 HTTP 服务端（不接桌面窗口），仍直接运行 `dict.exe` 或使用 Docker 部署。

### 纯后台 HTTP 模式（系统浏览器标签页）

```text
浏览器 Web UI（HTML/CSS/JS 已内嵌到 exe）
        │  http://127.0.0.1:8787/api/v1/...
        ▼
┌─────────────────────────────────────────────┐
│ Go 网关（单进程，标准库实现）                 │
│ · 路由 / 静态页面 / 参数与长度校验             │
│ · 假名优先的日英自动判断、按句分块与并发调度     │
│ · 模型下载（固定 revision + SHA-256 校验）      │
│ · 本地 Python 推理子进程生命周期守护            │
└──────────────────┬──────────────────────────┘
                   │ 127.0.0.1 随机端口 + 启动时随机 Bearer Token
                   ▼
┌─────────────────────────────────────────────┐
│ Python 常驻推理 Worker（不反复加载模型）       │
│ · 每个语言方向一个专用工作线程与队列           │
│ · 10–30ms 窗口内微批聚合（默认 batch≤8）      │
│ · 懒加载模型 / 常驻内存 / 可选低内存模式       │
└──────────────────┬──────────────────────────┘
                   │ CTranslate2 C++ int8 + SentencePiece
                   ▼
        models/ja-zh 与 models/en-zh
```

### 多人服务端模式（Go 网关 + 独立推理 Worker）

```text
用户浏览器 / 客户端 ──HTTPS──▶ 反向代理(Nginx/Caddy，TLS)
                                  │
                                  ▼
                     Go Gateway（可横向扩容，不持有模型）
                    /           |            \
                   ▼            ▼             ▼
             Worker #1     Worker #2      Worker #3
             (CTranslate2, 常驻权重, 微批队列, Bearer Token)
```

**为什么这样拆，而不是用自写 cgo 把 CTranslate2 静态塞进 Go？**
CTranslate2 官方维护稳定的 C++ 库与 Python 绑定，但没有官方 Go 绑定。自写 cgo wrapper 需要承担 C++ 内存释放、异常跨边界、ABI/线程安全和无 Windows 编译环境等问题。将推理隔离到 Worker 后：Go 保持纯标准库与快速构建；原生崩溃不会带走整个网关；本地与服务器共用一套 Go 接口；Worker 可以独立扩缩容、更新模型或放在 GPU/CPU 服务器上。

---

## 2. 本地立即可用（本机已生成便携包）

如果你是在当前交付机器上拿到项目，直接双击桌面 **Dict 离线翻译** 快捷方式，或者运行：

```text
dist/DictPortable/DictClient.exe
```

它会打开独立客户端窗口，**关闭窗口即自动停止 Go 和 Python 全部后台服务**，不弹终端。旧的 `dict.exe` 仍可用于纯后台 HTTP 服务（网页手动点“退出服务”或 Ctrl+C 结束）。

便携包已包含 `models/`、`runtime/python/`、`DictClient.exe` 和 `dict.ico`，无需联网或安装 Python。

如需重新生成桌面快捷方式：

```powershell
pwsh -ExecutionPolicy Bypass -File scripts/install-shortcut.ps1
```

> 若只想开发调试，也可执行 `go run ./cmd/dict`（这种终端运行方式仅用于开发，不是面向用户的最终形态）。

---

## 3. 从全新源码构建 Windows 本地版

前提：安装 Go 1.24+（本机已验证 Go 1.27.4），PowerShell 7，联网下载 Python 和模型。无需 gcc、CMake 或 Visual Studio。

在仓库根目录执行：

```powershell
pwsh -ExecutionPolicy Bypass -File scripts/setup-windows.ps1
```

脚本会自动完成：

1. 从 `python.org` 下载官方 CPython **3.12.10**，静默安装到项目内 `.runtime/python`（不改系统 PATH）。
2. 安装固定版本依赖：`ctranslate2==4.4.0`、`sentencepiece==0.2.3`、`psutil==7.2.2`、`setuptools==80.9.0`。
   - **为什么锁定 4.4.0**：在本开发机实测中，`ctranslate2` 4.6.3、4.9.5 以及沙箱 Python 3.13 环境在构造 `Translator` 时出现 `0xC0000005` 原生访问冲突；官方 Python 3.12.10 + CTranslate2 4.4.0 稳定通过日英双向真实推理。4.4.0 的旧 `pkg_resources` 警告属于已知良性警告。
3. 下载并逐文件做大小和 SHA-256 校验，拉取固定 revision 的两个模型（权重合计约 **159.5 MiB**）。
4. 编译 `-H=windowsgui -s -w` 的图形模式 `dict.exe`。
5. 生成便携包 `dist/DictPortable/`（包含模型和 Python 运行时）。

单独重新打包（例如只改了前端或 Go 代码）：

```powershell
pwsh -ExecutionPolicy Bypass -File scripts/package-windows.ps1 -IncludeModels -IncludeRuntime
```

### 可选低内存模式

默认两个模型首次使用后都会驻留内存（切换语言时无需重新加载）。若更在意省内存而非切换速度，可编辑便携目录中的 `config.json`（从 `config.example.json` 复制）：

```json
{
  "low_memory": true
}
```

`low_memory` 会在每次推理后卸载另一个方向的模型；重新切换语言时重新加载模型权重。也可以随时点击页面上的 **释放模型内存** 按钮手动卸载所有已驻留模型（进程保留）。

---

## 4. 部署到服务器（多人通过 HTTP 使用）

### 方式 A：Docker Compose（推荐，含双 Worker）

服务器需要 Docker Compose v2 和联网下载模型。仓库默认编排包含一个 Go 网关和两个 CPU 推理 Worker，共享一个模型卷：

```bash
cp deploy/.env.example deploy/.env
# 务必修改 deploy/.env 里的 DICT_API_KEY 与 DICT_WORKER_TOKEN，使用两个不同的长随机串
docker compose --env-file deploy/.env -f deploy/docker-compose.yml up -d --build
docker compose --env-file deploy/.env -f deploy/docker-compose.yml ps
```

- 首次启动时 Worker 会自动下载并校验模型到 Docker 命名卷 `mt-models`，下载期间容器健康检查处于启动期。
- 网关只暴露 `PUBLIC_PORT`（默认 `8787`），Worker 的 `8765` 端口不发布到宿主机公网。
- 网关按请求在 `DICT_INFERENCE_URLS` 中的 Worker 之间轮转，并把失败请求尝试切到另一个 Worker；Worker 内部做微批聚合，避免无限制 goroutine 同时跑原生模型推理。
- 所有 `/api/*` 请求（除开放静态页面与 `/healthz` 外）需带 `Authorization: Bearer <DICT_API_KEY>`。网页用户点击右上角 **访问设置** 填入 API Key，密钥只保存在当前页面内存里，不写入 localStorage。
- 公开互联网部署请在前面放 Nginx/Caddy/云负载均衡提供 HTTPS。不要把明文 HTTP 加密码直接暴露公网。限流默认读取 TCP 对端 IP，不信任伪造的 `X-Forwarded-For`；如在可信反代后按真实客户端 IP 限流，建议同时在反代层配置 `limit_req`。

调用示例：

```bash
curl http://服务器IP:8787/api/v1/translate \
  -H "Content-Type: application/json" \
  -H "Authorization: Bearer 你的API_KEY" \
  -d '{"text":"このツールは日本語と英語を中国語に翻訳します。","source":"auto","target":"zh"}'
```

### 方式 B：不用 Docker，手动启动独立 Worker

推理机（Linux/Windows 均可）安装 Python 3.12 和上面固定依赖后：

```bash
python scripts/download_models.py --root /srv/dict
DICT_WORKER_TOKEN='内部随机token' python internal/sidecar/worker.py \
  --host 0.0.0.0 --port 8765 --models-root /srv/dict/models \
  --intra-threads 2 --batch-size 8 --batch-wait-ms 20
```

然后在另一台机器（或同机）运行 Go 网关（不启动 Python）：

```bash
DICT_INFERENCE_URLS=http://worker1:8765,http://worker2:8765 \
DICT_WORKER_TOKEN='内部随机token' \
DICT_API_KEY='面向用户的API Key' \
DICT_OPEN_BROWSER=false \
./dict -listen 0.0.0.0:8787
```

也可以复制 `config.local.example.json` 为配置文件，通过 `-config /path/to/config.json` 加载（`config.json` 已在 `.gitignore` 中排除，避免误提交密钥）。

### 服务端并发与容量调优建议

- `DICT_INTRA_THREADS`（默认 `2`）控制每次 CTranslate2 推理使用 CPU 线程数；`WORKER_CPUS` 限制单个容器 CPU。核数有限时，不要让多个 Worker 各自拉满所有核。
- 网关 `DICT_MAX_CONCURRENT` 限制同时进入翻译管线的请求数（默认 `32`）。单个请求拆成多句后内部最多 4 段并发发给 Worker，由 Worker 队列合并成微批。
- `beam_size=4` 是质量与速度的折中；实时交互敏感可设 `1`（greedy），延迟通常明显下降，但译文质量也可能变化，请按语料实测。
- `DICT_RATE_PER_SECOND` 按来源 IP 做令牌桶限流（本地默认 `0` 不限，Docker 编排默认 `5`/秒）。

---

## 5. HTTP API

基础健康检查：

| 方法 | 路径 | 鉴权 | 说明 |
|---|---|---|---|
| GET | `/healthz` | 否 | 网关进程存活 |
| GET | `/api/v1/settings` | 是（若启用） | 公开运行参数，不含密钥 |
| GET | `/api/v1/status` | 是（若启用） | 推理端健康、已加载模型、Worker RSS、模型下载进度 |
| POST | `/api/v1/translate` | 是（若启用） | 翻译文本，JSON 请求 |
| POST | `/api/v1/models/download` | 是（若启用） | 本地模式后台下载模型：`{"direction":"ja-zh"}` / `"en-zh"` / `"all"` |
| POST | `/api/v1/models/unload` | 是（若启用） | 从内存卸载模型，保留 Worker 进程 |
| POST | `/api/v1/local/shutdown` | 仅本地模式且本地鉴权策略 | 从网页安全退出本地 Go 与 Python 服务 |

`POST /api/v1/translate` 请求字段：

```json
{"text": "Good morning. How are you?", "source": "auto", "target": "zh"}
```

- `source`：`auto`（默认）、`en`、`ja`。
- `target`：仅支持 `zh`（留空也按 `zh` 处理）。
- 响应包含 `text`、`detected_source`、`direction`、`model`、`queue_ms`、`inference_ms`（各分块推理时间之和）和 `total_ms`（端到端耗时）。
- 所有 POST 接口要求 `Content-Type: application/json`，以降低恶意网页跨站请求触发本地接口的风险。

---

## 6. 模型来源、许可与“市场验证”边界

| 方向 | 使用的仓库（固定 revision） | 大小（model.bin） | 来源与许可 | 说明 |
|---|---|---:|---|---|
| 英 → 中 | `Zoowr/opus-mt-en-zh-ct2-int8` (`ab1bacf...`) | 79,567,635 B | Apache-2.0；由官方 `Helsinki-NLP/opus-mt-en-zh` 量化为 CTranslate2 int8 | 官方基座有公开论文与广泛使用历史；本仓库中的量化发布版提供基座 revision 说明 |
| 日 → 中 | `guxiangzhuier/opus-mt-ja-zh-ct2-int8` (`095091c...`) | 79,568,155 B | 发布页标注 MIT，基座/训练数据来源未完整披露 | **社区直译微调模型**：本机真实样例效果良好，但不是 Helsinki 官方模型，不能宣传为经过大规模市场验证 |

补充说明：

1. 官方 Mozilla/Firefox Bergamot 模型生态中没有现成的日→中直连模型（官方常走日→英→中两跳）。本项目特意选用上面的**日→中直译模型**，避免两跳误差累积；代价是日语模型来源证明弱于英中模型。
2. 权重文件**不提交 Git 仓库**，由固定 commit revision 下载并按清单校验。日文模型如需商业使用或严肃业务使用，请自行确认许可链、用真实业务语料评测，或训练/替换合规日→中模型。
3. 这是神经机器翻译（机器学习序列到序列模型），不是查词表：词表只负责把句子切成子词，不可能靠词对词映射正确翻译语序和语法。你可以在项目根目录放 `glossary.json`（参考 `glossary.example.json`），对常见术语的固定中文译名做译后替换。

---

## 7. 本机实测结果（非泛化承诺）

测试环境：Windows 11，AMD Ryzen 5 5500U（6 核 12 线程），Python 3.12.10，CTranslate2 4.4.0，CPU int8，`beam_size=4`，`intra_threads=2`，`batch_size=8`。

- 磁盘：两个 `model.bin` 合计约 **151.8 MiB**；加上分词器、词表和 LICENSE，`models/` 目录实测约 **160.0 MB**。包含独立 Python 运行时的完整便携目录解压后实测约 **338 MB**（zip 压缩包会更小）。
- 内存：
  - Python Worker 空载未加载模型时 RSS 约 **27 MB**；
  - 英→中与日→中两个模型都加载并执行过推理后，Worker RSS 实测约 **268.6 MB**（不是早期口头估计的简单“文件大小×2”，Windows 分页和运行时堆都会影响 RSS）；
  - Go 网关本身不加载模型，便携版本地模式启动后进程 Working Set 实测约 **11.4 MB**；远程模式纯网关实测约 **10.3 MB**。
- 延迟（端到端经 Go HTTP，含 JSON/分句/队列）：
  - 首次触发英文模型加载与推理：约 **1.07 s**；日语模型首次加载推理：约 **0.49 s**（首个冷启动批次受线程初始化影响有波动）；
  - 模型驻留后的单句热态：`英→中` 约 **130–350 ms**，`日→中` 约 **210–290 ms**（随句长和 CPU 调度波动）；
  - 16 个并发请求（并发度 4）总墙钟约 **1.45 s**，平均单请求客户端等待约 **361 ms**。多句翻译按句拆开并行请求 Worker，再由 Worker 微批合并，避免官方模型卡提示的“多句塞一起可能丢句”问题。

在构建机上可重跑测试：

```powershell
go test ./...
go vet ./...
```

端到端冒烟测试（需本地服务正在运行）：`.runtime/python/python.exe scripts/smoke_test.py --base-url http://127.0.0.1:8787`（本地服务可加 `--shutdown` 在测完后自动优雅退出）。

---

## 8. 安全设计

- 本地模式只监听 `127.0.0.1`，并自动打开浏览器。Go 与 Python 之间的 HTTP 使用启动时 `crypto/rand` 生成的随机 Bearer Token，且 Worker 只绑定回环随机端口。
- 子进程启动时清理 `PYTHONPATH` 与 `__COMPAT_LAYER`，减少外部环境污染导致的原生加载异常。
- 模型下载使用固定 commit revision，不追踪可变 `main`；下载到 `.part` 后校验精确字节数和 SHA-256，再重命名落盘。Go 内建多镜像回退（默认 `hf-mirror.com` 与 `huggingface.co`），可在 `config.json` 中修改 `hf_endpoints` 顺序。
- 请求体最大 1 MiB、默认单请求最大 20,000 字符；服务端有并发槽位、每 IP 令牌桶和总超时。
- 浏览器静态页设置 CSP、`X-Frame-Options: DENY`、`nosniff`、`Cache-Control: no-store`（API），API Key 不落 localStorage。

---

## 9. 目录结构

```text
client/DictClient.cs      桌面客户端宿主：窗口句柄监控、Job Object 生命周期绑定、单实例互斥
assets/dict.ico           多尺寸应用图标（由 scripts/generate-icon.ps1 生成）
cmd/dict/                 Go 入口、参数与环境变量、进程生命周期
internal/core/            请求校验、假名优先语言识别、按句/段落切分、并发调度
internal/engine/          推理引擎接口与 HTTP Worker 池客户端
internal/model/           固定 revision 模型清单、进度与 SHA-256 校验下载
internal/sidecar/         Python 推理进程守护 + 内嵌 worker.py（CTranslate2 推理服务）
internal/gateway/         HTTP API、鉴权、限流、并发与超时控制
internal/webui/           go:embed 内嵌前端静态页面
scripts/                  Windows 安装/打包、模型下载、端到端冒烟脚本
deploy/                   Worker / Gateway Dockerfile、双 Worker Compose 配置
```

常见环境变量对应配置字段：`DICT_LISTEN`、`DICT_MODELS_DIR`、`DICT_DATA_DIR`、`DICT_PYTHON`、`DICT_HF_ENDPOINTS`、`DICT_INFERENCE_URLS`、`DICT_WORKER_TOKEN`、`DICT_API_KEY`、`DICT_AUTO_DOWNLOAD`、`DICT_MAX_TEXT_CHARS`、`DICT_MAX_CONCURRENT`、`DICT_INTRA_THREADS`、`DICT_BEAM_SIZE`、`DICT_BATCH_SIZE`、`DICT_BATCH_WAIT_MS`、`DICT_LOW_MEMORY`、`DICT_OPEN_BROWSER`。

---

## 10. 开源许可

本项目 Go、Python、前端与脚本代码采用 MIT License（见 `LICENSE`）。第三方组件与模型权利归各自权利人，详见 `THIRD_PARTY_NOTICES.md`。Python 运行时和依赖仅在本地 `runtime/python` 或 `dist/DictPortable` 打包时复制，不分发进 Git 仓库。
