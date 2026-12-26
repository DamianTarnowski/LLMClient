"""Check localized screens without starting MAUI or contacting a model."""
from pathlib import Path
import collections
import re
import sys
import xml.etree.ElementTree as ET

ROOT = Path(__file__).resolve().parents[1] / "LLMClient"
PAGES = (
    "MainPage", "LocalModelStatusView", "GgufModelManagerPage", "ModelSettingsPage",
    "ModelConfigurationPage", "TokenLabPage", "MemoryPage", "RagDocumentsPage", "SemanticSearchPage",
    "SourceCheckPage",
)
LANGUAGES = {
    "de-DE", "es-ES", "fr-FR", "it-IT", "ja-JP", "ko-KR", "nl-NL",
    "pl-PL", "pt-BR", "ru-RU", "tr-TR", "zh-CN",
}
# Computed resource names in status switches and audit rows.
DYNAMIC = {
    "Download", "Cancel", "RetryDownload", "NewModel", "EditModel",
    "Add", "Edit", "Delete", "LocalMissing", "LocalStored", "LocalRunning", "LocalModelError",
    "TokenExact", "TokenDifferent", "TokenInputUnsupported", "TokenizerUnavailable",
    "Loading", "LoadingModel", "LoadModel", "UnloadModel", "KeepSetting", "ApiKey",
    "ProfileSaved", "ProfileRemoved", "ProfileMissing", "ProfilePending", "ProfileUnavailable",
    "AuditSuggested", "AuditApplied", "AuditUndone", "AuditDismissed", "AuditConflict",
    "AuditSuperseded", "Suggest", "AutoExecute", "MemoryConflict", "MemoryChanged", "MemoryUnavailable",
    "MessageChanged", "MessageInterrupted", "ReplyMissing", "TestFailed", "TestSucceeded",
}


def resources(locale):
    suffix = f".{locale}" if locale else ""
    file = ROOT / "Resources" / f"Strings{suffix}.resx"
    pairs = [(node.attrib["name"], node.findtext("value", "")) for node in ET.parse(file).findall("data")]
    if len(pairs) != len(dict(pairs)):
        raise ValueError(f"{file.name} contains duplicate data names.")
    return dict(pairs)


def main():
    language_service = (ROOT / "Services" / "LocalizationService.cs").read_text(encoding="utf-8-sig")
    offered = set(re.findall(r'Code\s*=\s*"([\w-]+)"', language_service))
    if offered != LANGUAGES | {"en-US"}:
        raise ValueError("Check the language picker against the available resources.")

    names = set(DYNAMIC)
    for page in PAGES:
        file = ROOT / "Views" / f"{page}.xaml"
        ET.parse(file)
        names.update(re.findall(r"\{helpers:Translate\s+(\w+)\}", file.read_text(encoding="utf-8-sig")))
        for code in [file.with_name(file.name + ".cs"), *(ROOT / "ViewModels").glob({
            "RagDocumentsPage": "RagViewModel.cs", "LocalModelStatusView": "LocalModelStatusViewModel.cs",
            "SemanticSearchPage": "SemanticSearchViewModel.cs", "ModelSettingsPage": "ModelSettingsViewModel.cs",
            "ModelConfigurationPage": "ModelConfigurationViewModel.cs",
            "SourceCheckPage": "SourceCheckViewModel.cs",
        }.get(page, page + "ViewModel*.cs"))]:
            names.update(re.findall(r'(?:\bL|\b_?language)\??\["(\w+)"\]', code.read_text(encoding="utf-8-sig")))

    default = resources("")
    failures = []
    for locale in ["", *sorted(LANGUAGES)]:
        current = resources(locale)
        for key in sorted(names):
            value = current.get(key, "")
            if not value.strip():
                failures.append(f"{locale or 'en-US'} missing {key}")
                continue
            def slots(text):
                return collections.Counter(re.findall(r"\{(\d+)(?:[^}]*)\}", text))
            if slots(value) != slots(default.get(key, "")):
                failures.append(f"{locale} format arguments differ for {key}")
    if failures:
        for failure in failures:
            print(failure, file=sys.stderr)
        return 1
    print(f"Verified {len(names)} labels across {len(offered)} languages and {len(PAGES)} screens.")
    return 0


if __name__ == "__main__":
    sys.exit(main())
