import re
from dataclasses import dataclass
from html import escape
from pathlib import Path
from zipfile import BadZipFile


class DocumentError(Exception):
    pass


@dataclass(frozen=True)
class Paragraph:
    text: str
    heading: int = 0


@dataclass(frozen=True)
class Table:
    rows: tuple[tuple[str, ...], ...]


@dataclass(frozen=True)
class Page:
    number: int
    has_text: bool


Block = Paragraph | Table | Page


def paragraphs(text: str) -> list[Paragraph]:
    text = text.replace("\r\n", "\n").replace("\r", "\n")
    return [Paragraph(part.strip()) for part in re.split(r"\n[^\S\n]*\n", text) if part.strip()]


def read_word(path: Path) -> list[Block]:
    from docx import Document
    from docx.opc.exceptions import PackageNotFoundError
    from docx.text.paragraph import Paragraph as WordParagraph
    from lxml.etree import XMLSyntaxError

    try:
        document = Document(path)
    except (BadZipFile, PackageNotFoundError, XMLSyntaxError, KeyError, ValueError) as error:
        raise DocumentError("无法读取 DOCX。请确认文件可以在 Word 中打开。") from error

    blocks = []
    for element in document.iter_inner_content():
        if isinstance(element, WordParagraph):
            if not element.text.strip():
                continue
            style = element.style.style_id if element.style else ""
            heading = re.fullmatch(r"Heading([1-9])", style)
            level = min(int(heading[1]), 6) if heading else int(style == "Title")
            blocks.append(Paragraph(element.text.strip(), level))
        else:
            rows = tuple(
                ("",) * row.grid_cols_before
                + tuple(cell.text.strip() for cell in row.cells)
                + ("",) * row.grid_cols_after
                for row in element.rows
            )
            if rows:
                blocks.append(Table(rows))
    return blocks


def read_pdf(path: Path) -> list[Block]:
    from pypdf import PdfReader
    from pypdf.errors import PdfReadError

    blocks: list[Block] = []
    try:
        with path.open("rb") as stream:
            reader = PdfReader(stream)
            if reader.is_encrypted and not reader.decrypt(""):
                raise DocumentError("PDF 需要密码。请先解锁文件。")
            for index, page in enumerate(reader.pages, 1):
                text = paragraphs(page.extract_text() or "")
                blocks.append(Page(index, bool(text)))
                blocks.extend(text)
    except PdfReadError as error:
        raise DocumentError("无法读取 PDF。请确认文件有效且可以打开。") from error
    return blocks


def read_document(path: Path, encoding: str) -> list[Block]:
    suffix = path.suffix.lower()
    if suffix == ".txt":
        try:
            return paragraphs(path.read_text(encoding=encoding))
        except (UnicodeDecodeError, LookupError) as error:
            raise DocumentError("无法按指定编码读取 TXT。可以用 --encoding 指定实际编码，例如 gb18030。") from error
    try:
        if suffix == ".docx":
            return read_word(path)
        if suffix == ".pdf":
            return read_pdf(path)
    except ImportError as error:
        raise DocumentError("缺少文档读取依赖。请运行 py -m pip install -r requirements.txt。") from error
    raise DocumentError("支持的输入格式为 .docx、.pdf 和 .txt。")


def source_texts(blocks: list[Block]) -> list[str]:
    texts = []
    for block in blocks:
        if isinstance(block, Paragraph):
            texts.append(block.text)
        elif isinstance(block, Table):
            texts.extend(cell for row in block.rows for cell in row if cell)
    return list(dict.fromkeys(texts))


def render_preview(blocks: list[Block], translations: dict[str, str] | None = None, bilingual: bool = False) -> str:
    translations = translations or {}

    def preview_text(text: str) -> str:
        value = translations.get(text, text)
        if bilingual and text:
            value += f"\n原文  {text}"
        return value

    output = []
    for block in blocks:
        if isinstance(block, Page):
            page = f"第 {block.number} 页"
            output.append(page if block.has_text else f"{page}\n本页未提取到文本。")
        elif isinstance(block, Paragraph):
            output.append(preview_text(block.text))
        else:
            rows = []
            for row in block.rows:
                rows.append("  │  ".join(translations.get(cell, cell).replace("\n", " / ") for cell in row))
                if bilingual:
                    rows.append("原文  " + "  │  ".join(cell.replace("\n", " / ") for cell in row))
            output.append("\n".join(rows))
    return "\n\n".join(output)


def markdown_text(text: str) -> str:
    text = escape(text, quote=False)
    text = re.sub(r"([\\`*_{\[\]}|~])", r"\\\1", text)
    text = re.sub(r"(?m)^(\s*)([#=+\-])", r"\1\\\2", text)
    return re.sub(r"(?m)^(\s*[0-9]{1,9})([.)])(?=\s)", r"\1\\\2", text)


def render_markdown(blocks: list[Block], translations: dict[str, str], bilingual: bool) -> str:
    def translated(text: str) -> str:
        return markdown_text(translations.get(text, text))

    output = []
    for block in blocks:
        if isinstance(block, Page):
            output.append(f"## 第 {block.number} 页")
            if not block.has_text:
                output.append("*本页未提取到文本。*")
        elif isinstance(block, Paragraph):
            result = translated(block.text)
            if block.heading:
                result = f"{'#' * block.heading} {' '.join(result.splitlines())}"
            output.append(result)
            if bilingual:
                original = markdown_text(block.text).splitlines()
                output.append("\n".join(["> **原文**", ">", *(f"> {line}" for line in original)]))
        else:
            columns = max(map(len, block.rows))
            if not columns:
                continue
            table = [
                "| " + " | ".join(f"列 {index}" for index in range(1, columns + 1)) + " |",
                "| " + " | ".join(["---"] * columns) + " |",
            ]
            for row in block.rows:
                cells = []
                for cell in row:
                    value = translated(cell)
                    if bilingual and cell:
                        value += "\n**原文** " + markdown_text(cell)
                    cells.append(value.replace("\n", "<br>"))
                cells.extend([""] * (columns - len(cells)))
                table.append("| " + " | ".join(cells) + " |")
            output.append("\n".join(table))
    return "\n\n".join(output) + "\n"
