# 文档翻译工作台 · WinUI 3

## 启动

解压 Windows x64 运行包，双击 `DocumentWorkbench.exe`。请将应用和同目录的 `backend`、`runtime` 等文件一起保留。运行包自带 Windows App SDK、.NET 和 Python 文档处理环境。支持 Windows 11 和 Windows 10 2004 或更新版本的 x64 系统。

## 使用工作台

- **文件**支持一次导入多份 `.docx`、文本型 `.pdf` 和 `.txt`。点击文件名可预览提取的正文，双击可用系统关联应用打开原文件。
- **原文、译文、对照**是正文区的三种模式。在对照模式中，同一文本段的原文和译文在一行显示。翻译完成后会自动进入对照模式。
- **导出**将当前视图保存为 Markdown。对照模式下已有译文时，导出双语内容。可用 `Ctrl+O` 导入、`Ctrl+S` 导出。
- **文档对话**默认操作当前文件，也可用文件名指定已导入的文档。输入后点击发送按钮或按 `Ctrl+Enter`。
- **引用段落**时，先点击正文，再点击 **添加到对话**。按住 `Ctrl` 可多选不相邻的段落，按住 `Shift` 可连续选择。对照模式中点击哪一侧都会选中整行，同时引用对应的原文和译文。可分多次添加，也可切换文件后继续添加。每条引用都可单独移除，带引用的问答只使用选中的段落。

| 对话示例 | 操作 |
| --- | --- |
| 导入文件 | 打开文件选择窗口 |
| 列出文件 | 显示已导入的文件 |
| 打开 example.txt | 切换到已导入的示例并查看原文 |
| 翻译成英文并生成双语对照 | 翻译并打开左右对照 |
| 查看双语对照 | 并排查看已有的原文和译文 |
| 导出原文 / 导出双语译文 | 选择 Markdown 保存位置 |
| 总结这份文件 | 根据当前文件生成摘要 |
| 文档里的维护通知要求是什么？ | 根据当前文件回答问题 |

`examples` 文件夹提供示例文档和术语表。设置面板支持更改模型地址、模型名称、API Key、TXT 编码和 JSON 术语表。预览与导出原文在本地完成。翻译、摘要和问答需要有效的 API Key，缺少密钥时会提示打开设置。界面输入的密钥和对话仅保留在本次运行中。

扫描型 PDF 需要先做 OCR。Word 预览保留主要标题、段落和顶层表格的文本顺序。复杂版式可双击文件用原应用查看。摘要和问答支持最多 40,000 个字符的正文。长文档可以先引用要讨论的行，再发送问题。

## 构建源码

使用 x64 Windows 和 .NET 8 SDK。在源码目录执行以下命令。

```powershell
dotnet publish .\Workbench.csproj -c Release -r win-x64 --self-contained true -o .\publish
```

源码构建结果需要可用的 Python 3.10 或更新版本及其文档依赖。默认使用 `py.exe -3`，也可通过 `TRANSLATION_PYTHON` 指向准备好的 `python.exe`。

```powershell
py -3 -m venv .venv
.\.venv\Scripts\python.exe -m pip install -r .\backend\requirements.txt
$env:TRANSLATION_PYTHON = (Resolve-Path .\.venv\Scripts\python.exe).Path
.\publish\DocumentWorkbench.exe
```

应用以 C# 和 XAML 构建。WinUI 进程通过本地子进程的标准输入输出调用 `backend/bridge.py`。文档解析、模型请求和 Markdown 导出沿用原有的 Python 实现。
