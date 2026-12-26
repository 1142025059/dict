# Dict 翻译

一个轻量的 Windows 个人翻译小工具：**日文 / 英文 → 简体中文**。

它不依赖本地机器学习模型、不启动后端服务、不使用浏览器或 WebView，也不是 CLI：直接运行一个原生 C# WinForms 小窗口，通过模拟有道网页文本翻译的请求完成翻译。

![界面预览](docs/preview.png)

## 特点

- 纯原生 C# WinForms 桌面程序，单 exe 约 55 KB，启动快、内存占用低
- 日文 / 英文 → 简体中文，支持自动识别源语言
- 使用有道网页文本翻译接口（与 `fanyi.youdao.com` 普通文本翻译一致，非大模型、非官方开放 API）
- 无需登录、无需申请 API Key
- 全局快捷键 `Ctrl + Alt + T` 呼出并聚焦输入框
- 窗口内 `Ctrl + Enter` 快速翻译
- 一键复制译文，托盘右键可直接“翻译剪贴板内容”
- 自动保存本地翻译历史，可查看历史记录、占用磁盘大小，并按“最早的 N 条”清理或清空
- 关闭主窗口即完全退出进程，不常驻后台
- 代码中已抽离 `ITranslator` 接口，方便后续接入其他翻译服务

## 使用

1. 双击桌面的 **Dict 翻译** 快捷方式（或运行 `dist\Dict.exe`）。
2. 输入或粘贴日文 / 英文，按 `Ctrl + Enter` 或点击“翻译”。
3. 点击“复制译文”复制结果。
4. 点击“历史记录”可查看已保存的翻译记录和磁盘占用，选择“清理最早 N 条”“删除选中”或“清空全部”。
5. 关闭窗口即完全退出；`Ctrl + Alt + T` 可在任意窗口呼出。

历史记录默认保存在 `%LocalAppData%\DictTranslation\history.json`，仅保存在本机；历史窗口顶部会显示当前条数、占用磁盘大小和完整文件路径。

## 构建

项目不依赖 .NET SDK，直接使用 Windows 自带的 .NET Framework 4.x 编译器 `csc.exe`（C# 5 语法兼容）：

```powershell
powershell -ExecutionPolicy Bypass -File scripts\build.ps1
```

构建产物位于 `dist\Dict.exe`。

创建桌面快捷方式：

```powershell
powershell -ExecutionPolicy Bypass -File scripts\install-shortcut.ps1
```

依赖仅包含 .NET Framework 4.8 自带程序集：

- `System.Windows.Forms` / `System.Drawing`（界面）
- `System.Net.Http` / `System.Net`（HTTP 请求与 Cookie）
- `System.Web.Extensions`（`JavaScriptSerializer` 解析 JSON）
- `System.Security.Cryptography`（MD5 与 AES 解密）

## 实现说明

`src/Translation/YoudaoWebTranslator.cs` 模拟有道网页文本翻译的完整流程：

1. `GET https://fanyi.youdao.com/` 获取访客 Cookie（`OUTFOX_SEARCH_USER_ID`，域为 `.youdao.com`）；
2. `GET https://dict.youdao.com/webtranslate/key` 携带时间戳与 `MD5` 签名，获取本次请求的 `secretKey`、`aesKey`、`aesIv`；
3. `POST https://dict.youdao.com/webtranslate` 提交表单，参数与网页端一致（`from=auto` / `ja` / `en`、`to=zh-CHS`、`useTerm=false`、`yduuid=abcdefg` 等）；
4. 响应为 URL-safe Base64 密文，使用 `AES-128-CBC` 解密（密钥和 IV 分别是对应字符串的 UTF-8 字节做 MD5），解析 JSON 中的 `translateResult[].tgt`。

注意事项：

- 网页接口并非官方开放 API，可能随有道前端更新而变化；若失效，通常需要更新 `YoudaoWebTranslator.cs` 中的接口地址、公共参数或签名方式。
- 请求频率过高时服务端可能返回 `code=50`，程序会提示稍后重试，不会高频自动重试。
- 原文会发送到有道服务器；仅建议个人日常使用，不要提交敏感内容。
- 单次最多 5000 个字符，与网页文本翻译输入框限制一致。

## 目录结构

```text
dict/
├─ assets/dict.ico              # 程序图标
├─ docs/preview.png             # 界面预览
├─ scripts/build.ps1            # 使用 csc 编译，输出 dist/Dict.exe
├─ scripts/install-shortcut.ps1 # 创建桌面快捷方式
├─ src/
│  ├─ Program.cs                # 入口、单实例
│  ├─ MainForm.cs               # WinForms 界面、热键、托盘
│  ├─ app.manifest              # DPI 与系统兼容性清单
│  ├─ History/
│  │  ├─ TranslationRecord.cs   # 历史记录数据模型
│  │  ├─ TranslationHistoryStore.cs # 本地历史读写、清理与磁盘大小
│  │  └─ HistoryForm.cs         # 历史记录查看与清理窗口
│  └─ Translation/
│     ├─ ITranslator.cs         # 翻译适配接口
│     └─ YoudaoWebTranslator.cs # 有道网页接口适配器
├─ dist/                        # 构建产物（已忽略，不提交）
├─ .gitignore
├─ LICENSE
└─ README.md
```

## 免责声明

本项目为个人自用工具，与有道官方无关，仅通过公开网页前端相同的方式请求文本翻译结果。请遵守目标网站的使用条款，合理控制使用频率。