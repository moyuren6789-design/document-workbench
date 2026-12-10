import argparse
import json
import os
import sys
from pathlib import Path
from tempfile import NamedTemporaryFile

from documents import DocumentError, read_document, render_markdown, source_texts
from provider import TranslationError, create_translator, translate_texts


def load_glossary(path: Path | None) -> dict[str, str]:
    if path is None:
        return {}
    try:
        data = json.loads(path.read_text(encoding="utf-8-sig"))
    except ValueError as error:
        raise DocumentError("请使用 UTF-8 JSON 术语表，例如 {\"source term\": \"译名\"}。") from error
    if not isinstance(data, dict) or not all(
        key.strip() and isinstance(value, str) and value.strip() for key, value in data.items()
    ):
        raise DocumentError("术语表应为 JSON 对象，原词和译名都应是非空字符串。")
    return data


def write_markdown(path: Path, text: str) -> None:
    path.parent.mkdir(parents=True, exist_ok=True)
    with NamedTemporaryFile(
        "w", encoding="utf-8", newline="\n", dir=path.parent, prefix=".translation-", delete=False,
    ) as stream:
        temporary = Path(stream.name)
        try:
            stream.write(text)
            stream.close()
            if os.name == "nt":
                temporary.rename(path)
            else:
                os.link(temporary, path)
        finally:
            temporary.unlink(missing_ok=True)


def build_parser() -> argparse.ArgumentParser:
    parser = argparse.ArgumentParser(description="读取 DOCX、PDF 或 TXT，翻译后导出 Markdown。")
    parser.add_argument("input", type=Path, help="输入文件路径")
    parser.add_argument("-o", "--output", type=Path, help="输出 .md 文件路径，默认写在源文件旁")
    parser.add_argument("--target", default="简体中文", help="目标语言，默认为简体中文")
    parser.add_argument("--glossary", type=Path, help="UTF-8 JSON 术语表")
    parser.add_argument("--encoding", default="utf-8-sig", help="TXT 文件编码，默认 UTF-8")
    parser.add_argument("--model", help="模型名称，可用 TRANSLATION_MODEL 设置")
    parser.add_argument("--base-url", help="兼容接口根地址，可用 TRANSLATION_BASE_URL 设置")
    mode = parser.add_mutually_exclusive_group()
    mode.add_argument("--bilingual", action="store_true", help="输出译文并附上对应原文")
    mode.add_argument("--extract-only", action="store_true", help="只提取原文，无需模型配置")
    return parser


def run(args: argparse.Namespace) -> Path:
    suffix = "extracted" if args.extract_only else "translated"
    output = args.output or args.input.with_suffix(f".{suffix}.md")
    if output.suffix.lower() != ".md":
        raise DocumentError("输出文件扩展名应为 .md。")
    if output.exists() or output.is_symlink():
        raise DocumentError(f"输出文件已存在，请选择新路径。{output}")

    blocks = read_document(args.input, args.encoding)
    texts = source_texts(blocks)
    if not texts:
        tip = "如果是扫描件，请先做 OCR。" if args.input.suffix.lower() == ".pdf" else ""
        raise DocumentError(f"没有提取到可处理的正文。{tip}")

    translations = {}
    if not args.extract_only:
        target = args.target.strip()
        if not target:
            raise DocumentError("请指定非空的目标语言。")
        glossary = load_glossary(args.glossary)
        translator = create_translator(args.base_url or "", args.model or "")
        def report_progress(index: int, total: int) -> None:
            print(f"正在翻译第 {index}/{total} 批…", file=sys.stderr, flush=True)

        translations = translate_texts(texts, translator, target, glossary, report_progress)

    write_markdown(output, render_markdown(blocks, translations, args.bilingual))
    return output.resolve()


def main() -> int:
    args = build_parser().parse_args()
    try:
        output = run(args)
    except FileExistsError:
        print("错误：输出文件已存在，请选择新路径。", file=sys.stderr)
        return 1
    except (DocumentError, TranslationError, OSError, ValueError) as error:
        print(f"错误：{error}", file=sys.stderr)
        return 1
    except KeyboardInterrupt:
        print("\n已取消。", file=sys.stderr)
        return 130
    print(f"已生成 {output}")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
