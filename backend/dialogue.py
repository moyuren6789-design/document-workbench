import re
from dataclasses import dataclass
from pathlib import Path


HELP = (
    "输入「列出文件」查看已导入的文件，或用「打开 example.txt」切换。\n"
    "可以说「查看原文」「翻译成英文并生成双语对照」「查看双语对照」「导出双语译文」或「总结这份文件」。"
)


class DialogueError(Exception):
    pass


@dataclass(frozen=True)
class Action:
    kind: str
    file: Path | None = None
    target: str = ""
    bilingual: bool | None = None
    export: str = ""


def resolve_name(name: str, paths: list[Path]) -> Path:
    name = name.strip(" \t'\"“”‘’「」《》@")
    matches = [path for path in paths if path.name.casefold() == name.casefold()]
    if not matches:
        matches = [path for path in paths if path.stem.casefold() == name.casefold()]
    if len(matches) == 1:
        return matches[0]
    if matches:
        raise DialogueError("有多个同名文件。请在文件列表中选中要操作的那一份。")
    raise DialogueError(f"文件列表中没有「{name}」。请先导入文件。")


def parse_action(message: str, paths: list[Path]) -> Action:
    command = message.strip().rstrip("。！! ")
    command = re.sub(r"^(?:(?:麻烦|请|帮我|给我|能否|能不能|可以)[ \t]*)+", "", command)
    if re.fullmatch(r"帮助|用法|你能做什么[？?]?", command):
        return Action("help")
    if re.fullmatch(r"(?:(?:列出|显示|查看)(?:所有|已导入的)?(?:文件|文档)(?:列表)?|文件列表)", command):
        return Action("list")
    if re.fullmatch(r"(?:导入|添加|打开)(?:新|本地)?(?:文件|文档)?", command):
        return Action("import")
    if re.match(r"^(?:不要|不用|先别|别|停止|取消|删除|移动|重命名)", command):
        raise DialogueError("可以输入「帮助」查看可用的文件操作。")

    file = None
    names = sorted({path.name for path in paths}, key=len, reverse=True)
    for name in names:
        match = re.search(rf"(?<![A-Za-z0-9_.]){re.escape(name)}(?![A-Za-z0-9_.])", command, re.I)
        if match:
            file = resolve_name(name, paths)
            command = command[:match.start()] + command[match.end():]
            command = re.sub(r"[“”\"‘’「」《》@`]", "", command).strip()
            break
    if not file and re.match(r"^(?:把|将|打开|切换|选中|查看|翻译|总结|导出)", command):
        if re.search(r"\.(?:docx|pdf|txt)(?![A-Za-z0-9_.])", command, re.I):
            raise DialogueError("文件列表中没有指令里的文档。请先导入该文件。")

    opened = re.fullmatch(r"(?:打开|切换(?:到)?|选中)\s*(.*)", command)
    if opened and not re.match(r"^(?:并|然后)\s*翻译", opened[1]):
        return Action("view_source", file or resolve_name(opened[1], paths))

    command = re.sub(r"^(?:(?:把|将|对|打开后|打开\s*(?:并|然后))\s*)+", "", command)
    command = re.sub(r"^(?:(?:这|该|当前的?)(?:份|个)?(?:文件|文档)|全文|原文)\s*", "", command)
    if re.match(r"^翻译(?:成|为|到|一下|全文|文档|原文|这份|该文件|当前|\s|并|，|,|$)", command):
        language = re.search(r"^翻译\s*(?:成|为|到)\s*(.+?)(?=\s*(?:[，,。！!?？；;]|并|然后|同时|不要|无需|只要|保留|生成|输出|导出|保存|双语|对照)|$)", command)
        target = language[1].strip().removesuffix("版本").strip() if language else ""
        if re.search(r"(?:不要|无需)双语|只要译文", command):
            bilingual = False
        elif re.search(r"双语|(?:中英|原译文?)对照|保留原文", command):
            bilingual = True
        else:
            bilingual = None
        export = "translation" if re.search(r"(?:并|然后|同时)\s*(?:直接)?(?:导出|保存)", command) else ""
        return Action("translate", file, target, bilingual, export)
    if re.fullmatch(r"(?:查看|显示|预览|提取)(?:一下)?(?:原文|正文|文件|文档|全文|文本)?", command):
        return Action("view_source", file)
    if re.fullmatch(r"(?:查看|显示|预览)(?:一下)?(?:译文|翻译结果|双语译文)", command):
        return Action("view_translation", file)
    if re.fullmatch(r"(?:(?:查看|显示|预览)(?:一下)?(?:双语对照|原文和译文|对照)|对照(?:原文和译文|原文与译文))", command):
        return Action("view_comparison", file)
    if re.fullmatch(r"(?:导出|保存)(?:一下)?(?:成)?(?:双语(?:对照|译文)?|译文|翻译结果|原文|正文|全文|结果|为\s*[Mm]arkdown)?", command):
        if re.search(r"原文|正文|全文", command):
            export = "source"
        elif "双语" in command:
            export = "bilingual"
        elif re.search(r"译文|翻译结果", command):
            export = "translation"
        else:
            export = "current"
        return Action("export", file, export=export)
    if re.match(r"^(?:总结|概括|概述|生成摘要|写个?摘要|提炼要点)", command):
        return Action("summary", file)
    return Action("question", file)
