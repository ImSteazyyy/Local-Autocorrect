from __future__ import annotations

import argparse
from collections import defaultdict
from dataclasses import dataclass
import gzip
from pathlib import Path
import re
import struct
import unicodedata


@dataclass(frozen=True)
class Rule:
    prefix: bool
    crosses: bool
    strip: str
    addition: str
    continuation: tuple[str, ...]
    condition: re.Pattern[str]

    def apply(self, stem: str) -> str | None:
        if not self.condition.search(stem):
            return None
        if self.prefix:
            return self.addition + stem[len(self.strip):] if stem.startswith(self.strip) else None
        if not self.strip:
            return stem + self.addition
        if stem.endswith(self.strip):
            return stem[:-len(self.strip)] + self.addition
        return None


def normalize(word: str) -> bytes | None:
    word = unicodedata.normalize("NFC", word).lower().replace("’", "'")
    if 2 <= len(word) <= 48 and all(part.isalpha() for part in word.split("'")):
        return word.encode("utf-8")
    return None


def expand(dictionary: Path, affixes: Path) -> set[bytes]:
    lines = [line.split() for line in affixes.read_text(encoding="utf-8-sig").splitlines()]
    directives = {f[0]: f[1] for f in lines if len(f) >= 2 and f[0] in {
        "FLAG", "NEEDAFFIX", "FORBIDDENWORD", "ONLYINCOMPOUND", "CIRCUMFIX", "SET"
    }}
    flag_type = directives.get("FLAG", "UTF-8")
    if directives.get("SET") != "UTF-8" or flag_type not in {"UTF-8", "long"}:
        raise ValueError(f"Unsupported dictionary encoding or flags in {affixes.name}")
    flag_width = 2 if flag_type == "long" else 1

    def flags(value: str) -> tuple[str, ...]:
        if len(value) % flag_width:
            raise ValueError(f"Invalid flag sequence in {affixes.name}: {value!r}")
        return tuple(value[i:i + flag_width] for i in range(0, len(value), flag_width))

    forbidden_flag = directives.get("FORBIDDENWORD")
    compound_flag = directives.get("ONLYINCOMPOUND")
    no_standalone = {d for d in (directives.get("NEEDAFFIX"), directives.get("CIRCUMFIX")) if d}
    rules: dict[str, list[Rule]] = defaultdict(list)
    crosses: dict[tuple[str, str], bool] = {}
    for fields in lines:
        if not fields or fields[0] not in {"PFX", "SFX"}:
            continue
        if len(fields) == 4:
            crosses[fields[0], fields[1]] = fields[2] == "Y"
            continue
        kind, flag, strip, addition, condition = fields[:5]
        prefix = kind == "PFX"
        body, _, next_flags = addition.partition("/")
        regex = "." if condition == "." else "^" + condition if prefix else condition + "$"
        rules[flag].append(Rule(prefix, crosses[kind, flag], "" if strip == "0" else strip,
                                "" if body == "0" else body, flags(next_flags), re.compile(regex)))

    forms: set[bytes] = set()
    forbidden: set[bytes] = set()

    def add(word: str) -> None:
        encoded = normalize(word)
        if encoded:
            forms.add(encoded)

    for line in dictionary.read_text(encoding="utf-8-sig").splitlines()[1:]:
        stripped = line.strip()
        if not stripped or stripped.startswith(("#", "/")):
            continue
        stem, _, suffix = stripped.split()[0].partition("/")
        if "\\" in stem or "\\" in suffix or not normalize(stem):
            continue
        stem_flags = flags(suffix)
        if forbidden_flag in stem_flags:
            forbidden.add(normalize(stem))
            continue
        if compound_flag in stem_flags:
            continue
        if no_standalone.isdisjoint(stem_flags):
            add(stem)
        entries = [rule for flag in stem_flags for rule in rules.get(flag, ())]
        prefixes = [rule for rule in entries if rule.prefix and rule.crosses]
        for rule in entries:
            if forbidden_flag in rule.continuation or compound_flag in rule.continuation:
                continue
            candidate = rule.apply(stem)
            if not candidate:
                continue
            if no_standalone.isdisjoint(rule.continuation):
                add(candidate)
                if not rule.prefix and rule.crosses:
                    for prefix in prefixes:
                        if not no_standalone.isdisjoint(prefix.continuation):
                            continue
                        combined = prefix.apply(candidate)
                        if combined:
                            add(combined)
            for flag in rule.continuation:
                for following in rules.get(flag, ()):
                    if following.prefix != rule.prefix or not no_standalone.isdisjoint(following.continuation):
                        continue
                    if forbidden_flag in following.continuation or compound_flag in following.continuation:
                        continue
                    if directives.get("CIRCUMFIX") in rule.continuation:
                        continue
                    expanded = following.apply(candidate)
                    if expanded:
                        add(expanded)
    return forms - forbidden


def save_catalog(path: Path, forms: set[bytes]) -> None:
    with path.open("xb") as file, gzip.GzipFile(filename="", fileobj=file, mode="wb", mtime=0) as compressed:
        compressed.write(struct.pack("<4sI", b"ALF1", len(forms)))
        previous = b""
        for index, word in enumerate(sorted(forms)):
            if index % 16 == 0:
                previous = b""
            prefix = 0
            limit = min(len(previous), len(word))
            while prefix < limit and previous[prefix] == word[prefix]:
                prefix += 1
            suffix = word[prefix:]
            compressed.write(bytes((prefix, len(suffix))) + suffix)
            previous = word


def main() -> None:
    parser = argparse.ArgumentParser(description="Build standalone French and Spanish acceptance catalogs")
    base = Path(__file__).parent
    parser.add_argument("--source", type=Path, default=base / "source")
    parser.add_argument("--output", type=Path, default=base)
    args = parser.parse_args()
    args.output.mkdir(parents=True, exist_ok=True)
    for code, variants in {
        "fr": ("fr",),
        "es": ("es_ES", "es_MX", "es_AR"),
    }.items():
        forms: set[bytes] = set()
        for variant in variants:
            path = args.source / code / variant
            expanded = expand(path.with_suffix(".dic"), path.with_suffix(".aff"))
            print(f"{variant}: {len(expanded):,} standalone forms", flush=True)
            forms.update(expanded)
        save_catalog(args.output / (code + ".lex.gz"), forms)
        print(f"{code}: {len(forms):,} unique forms", flush=True)


if __name__ == "__main__":
    main()
