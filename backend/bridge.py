"""Local, line-oriented bridge between the WinUI workbench and the document engine."""

import json
import sys
from dataclasses import asdict, dataclass, field
from pathlib import Path

from dialogue import HELP, DialogueError, parse_action
from documents import Block, DocumentError, Page, Paragraph, Table, read_document, render_markdown, render_preview, source_texts
from provider import ApiKeyRequired, TranslationError, create_translator, translate_texts
from translate import load_glossary, write_markdown


@dataclass
class OpenDocument:
    signature: tuple[int, int, str]
    blocks: list[Block]
    translated: dict[str, str] = field(default_factory=dict)
    bilingual: bool = False
    target: str = ""
    history: list[tuple[str, str]] = field(default_factory=list)

    def preview_rows(self) -> list[dict]:
        rows = []
        for block in self.blocks:
            if isinstance(block, Page):
                original = f"第 {block.number} 页" if block.has_text else f"第 {block.number} 页 · 未提取到文本"
                rows.append({"kind": "page", "original": original, "translation": original})
            elif isinstance(block, Paragraph):
                rows.append({
                    "kind": "heading" if block.heading else "paragraph",
                    "original": block.text,
                    "translation": self.translated.get(block.text, ""),
                })
            elif isinstance(block, Table):
                for cells in block.rows:
                    rows.append({
                        "kind": "table",
                        "original": "  │  ".join(cell.replace("\n", " / ") for cell in cells),
                        "translation": "  │  ".join(self.translated.get(cell, "").replace("\n", " / ") for cell in cells)
                        if self.translated else "",
                    })
        return rows

    def snapshot(self) -> dict:
        return {
            "rows": self.preview_rows(),
            "translated": bool(self.translated),
            "bilingual": self.bilingual,
            "target": self.target,
            "pages": sum(isinstance(block, Page) for block in self.blocks),
        }

    @staticmethod
    def checked_quote(path: Path, rows: list[dict], selection: dict) -> dict:
        number = selection.get("number")
        error = "引用对应的内容已变化。请重新选中该行并添加到对话。"
        if type(number) is not int or not 1 <= number <= len(rows) or rows[number - 1]["kind"] == "page":
            raise DocumentError(error)
        quote = {"file": path.name, "number": number}
        for side in ("original", "translation"):
            value = selection.get(side)
            if value is not None:
                if not value or value != rows[number - 1][side]:
                    raise DocumentError(error)
                quote[side] = value
        if len(quote) == 2:
            raise DocumentError("选中的引用没有正文。")
        return quote


class WorkbenchEngine:
    def __init__(self):
        self.documents: dict[Path, OpenDocument] = {}

    @staticmethod
    def signature(path: Path, encoding: str) -> tuple[int, int, str]:
        status = path.stat()
        return status.st_mtime_ns, status.st_size, encoding if path.suffix.lower() == ".txt" else ""

    def load(self, path: Path, encoding: str) -> OpenDocument:
        signature = self.signature(path, encoding)
        document = self.documents.get(path)
        if document and document.signature == signature:
            return document
        blocks = read_document(path, encoding)
        if not source_texts(blocks):
            tip = "扫描件可先进行 OCR。" if path.suffix.lower() == ".pdf" else ""
            raise DocumentError(f"这个文件没有可处理的正文。{tip}")
        if self.signature(path, encoding) != signature:
            raise DocumentError("文件内容刚刚发生变化，请重新打开。")
        document = OpenDocument(signature, blocks)
        self.documents[path] = document
        return document

    def dispatch(self, request: dict, progress):
        operation = request["op"]
        if operation == "route":
            action = parse_action(request["text"], [Path(path) for path in request["files"]])
            return {**asdict(action), "file": str(action.file) if action.file else None, "help": HELP}

        encoding = request.get("encoding") or "utf-8-sig"
        translator = None
        if operation in {"translate", "review", "test_connection"}:
            config = request.get("config", {})
            translator = create_translator(config.get("baseUrl", ""), config.get("model", ""), config.get("apiKey", ""))
        if operation == "test_connection":
            return translator.test_connection()
        if operation == "review" and request.get("selections"):
            selections = request["selections"]
            documents = {}
            quotes = []
            for selection in selections:
                path = Path(selection["path"])
                if path not in documents:
                    document = self.load(path, encoding)
                    documents[path] = document.signature, document.preview_rows()
                quotes.append(OpenDocument.checked_quote(path, documents[path][1], selection))
            answer = translator.ask_document("", request["text"], request.get("summary", False), selected_rows=quotes)
            for path, (signature, _) in documents.items():
                if self.signature(path, encoding) != signature:
                    raise DocumentError("分析期间引用文件发生变化。请重新选中段落后再提问。")
            return {"answer": answer}

        path = Path(request["path"])
        document = self.load(path, encoding)
        if operation == "load":
            return document.snapshot()
        if operation == "export":
            output = Path(request["output"])
            if output.suffix.lower() != ".md":
                raise DocumentError("输出文件扩展名应为 .md。")
            mode = request["mode"]
            is_source = mode == "source"
            if not is_source and not document.translated:
                raise DocumentError("请先生成译文，再导出翻译结果。")
            bilingual = mode == "bilingual" or (mode == "translation" and document.bilingual)
            content = render_markdown(document.blocks, {} if is_source else document.translated, bilingual)
            try:
                write_markdown(output, content)
            except FileExistsError as error:
                raise DocumentError("所选文件已存在。请选择一个新的文件名。") from error
            return {"output": str(output)}

        if operation not in {"translate", "review"}:
            raise DocumentError("无法识别这个文件操作。")
        if operation == "translate":
            target = request["target"].strip()
            if not target:
                raise DocumentError("请选择目标语言。")
            glossary_path = config.get("glossary")
            glossary = load_glossary(Path(glossary_path) if glossary_path else None)
            translated = translate_texts(source_texts(document.blocks), translator, target, glossary, progress)
            if self.signature(path, encoding) != document.signature:
                raise DocumentError("翻译期间原文件发生变化。请重新翻译。")
            document.translated = translated
            document.target = target
            document.bilingual = bool(request.get("bilingual"))
            return document.snapshot()

        message = request["text"]
        answer = translator.ask_document(render_preview(document.blocks), message, request.get("summary", False), document.history)
        if self.signature(path, encoding) != document.signature:
            raise DocumentError("分析期间原文件发生变化。请根据新内容重新提问。")
        document.history = [*document.history[-3:], (message, answer)]
        return {"answer": answer}


def reply(data: dict) -> None:
    print(json.dumps(data, ensure_ascii=False), flush=True)


def main() -> None:
    sys.stdin.reconfigure(encoding="utf-8")
    sys.stdout.reconfigure(encoding="utf-8", errors="backslashreplace")
    engine = WorkbenchEngine()
    for line in sys.stdin:
        try:
            request = json.loads(line)
            result = engine.dispatch(request, lambda index, total: reply({"progress": f"正在翻译第 {index}/{total} 批…"}))
            reply({"ok": True, "result": result})
        except ApiKeyRequired as error:
            reply({"ok": False, "code": "api_key_required", "error": str(error)})
        except (DocumentError, DialogueError, TranslationError, OSError, ValueError, KeyError) as error:
            reply({"ok": False, "error": str(error)})
        except Exception as error:
            print(f"{type(error).__name__} in document engine", file=sys.stderr, flush=True)
            reply({"ok": False, "error": "文档引擎遇到了意外错误。请确认文件可以正常打开。"})


if __name__ == "__main__":
    main()
