"""Expand the pinned UTF-8 Hunspell catalogs for isolated-word recognition.

Compound numbers, multiword expressions and continuation flags are outside
this generator. Unsupported morphology directives fail the build explicitly.
"""

import argparse
from collections import defaultdict
from dataclasses import dataclass
import gzip
from pathlib import Path
import re
import struct
import unicodedata


@dataclass(frozen=True)
class Affix:
    prefix: bool
    crosses: bool
    strip: str
    addition: str
    condition: re.Pattern

    def apply(self, stem):
        if not self.condition.search(stem):
            return None
        if self.prefix:
            if stem.startswith(self.strip):
                return self.addition + stem[len(self.strip):]
        elif not self.strip:
            return stem + self.addition
        elif stem.endswith(self.strip):
            return stem[:-len(self.strip)] + self.addition
        return None


def read_rules(path):
    rules = defaultdict(list)
    headers = {}
    standalone_exclusions = set()
    unsupported = {"AF", "FLAG", "NEEDAFFIX", "CIRCUMFIX", "COMPLEXPREFIXES", "KEEPCASE", "FULLSTRIP"}
    for line in path.read_text(encoding="utf-8-sig").splitlines():
        fields = line.split()
        if not fields or line.lstrip().startswith("#"):
            continue
        key = fields[0]
        if key in unsupported:
            raise ValueError(f"{path.name}: unsupported directive {key}")
        if key in {"FORBIDDENWORD", "ONLYINCOMPOUND"}:
            standalone_exclusions.add(fields[1])
        if key not in {"PFX", "SFX"}:
            continue
        prefix = key == "PFX"
        flag = fields[1]
        if len(fields) == 4:
            if len(flag) != 1 or fields[2] not in {"Y", "N"}:
                raise ValueError(f"{path.name}: invalid affix header {line}")
            headers[key, flag] = (fields[2] == "Y", int(fields[3]))
            continue
        crosses, remaining = headers[key, flag]
        if remaining <= 0 or "/" in fields[3]:
            raise ValueError(f"{path.name}: unsupported affix rule {line}")
        condition = fields[4]
        if condition != "." and not re.fullmatch(r"(?:[\w'-]|\[\^?[\w'-]+\])+", condition):
            raise ValueError(f"{path.name}: unsupported condition {condition}")
        expression = "." if condition == "." else "^" + condition if prefix else condition + "$"
        strip, addition = ("" if value == "0" else value for value in fields[2:4])
        rules[flag].append(Affix(prefix, crosses, strip, addition, re.compile(expression)))
        headers[key, flag] = (crosses, remaining - 1)
    if any(remaining for _, remaining in headers.values()):
        raise ValueError(f"{path.name}: incorrect affix count")
    return rules, standalone_exclusions


def normalize(word):
    word = unicodedata.normalize("NFC", word).lower().replace("’", "'")
    if len(word) < 2 or len(word) > 48:
        return None
    if all(part.isalpha() for part in word.split("'")):
        return word.encode("utf-8")
    return None


def expand(dictionary, affixes, cross_product):
    rules, standalone_exclusions = read_rules(affixes)
    forms = set()

    def add(word):
        encoded = normalize(word)
        if encoded:
            forms.add(encoded)

    for number, line in enumerate(dictionary.read_text(encoding="utf-8-sig").splitlines()[1:], 1):
        if number % 20000 == 0:
            print(f"  {number:,} lemmi, {len(forms):,} forme", flush=True)
        stripped = line.strip()
        if not stripped or stripped.startswith(("/", "#")):
            continue
        token = stripped.split()[0]
        if "\\" in token:
            continue
        stem, _, flags = token.partition("/")
        if not normalize(stem) or standalone_exclusions.intersection(flags):
            continue
        add(stem)
        applicable = [rule for flag in flags for rule in rules.get(flag, ())]
        prefixes = [rule for rule in applicable if rule.prefix and rule.crosses and rule.apply(stem) is not None] if cross_product else []
        for rule in applicable:
            candidate = rule.apply(stem)
            if candidate is None:
                continue
            add(candidate)
            if not rule.prefix and rule.crosses:
                for prefix in prefixes:
                    combined = prefix.apply(candidate)
                    if combined:
                        add(combined)
    return forms


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--source", type=Path, default=Path(__file__).parent / "source")
    parser.add_argument("--output", type=Path, default=Path(__file__).parent)
    args = parser.parse_args()
    args.output.mkdir(parents=True, exist_ok=True)
    for locale in ("it_IT", "en_US"):
        print(f"Espansione {locale}…", flush=True)
        forms = expand(args.source / (locale + ".dic"), args.source / (locale + ".aff"), cross_product=locale == "en_US")
        target = args.output / (locale + ".lex.gz")
        with target.open("xb") as file, gzip.GzipFile(filename="", fileobj=file, mode="wb", mtime=0) as compressed:
            compressed.write(struct.pack("<4sI", b"ALF1", len(forms)))
            previous = b""
            for index, word in enumerate(sorted(forms)):
                if index % 16 == 0:
                    previous = b""
                prefix = 0
                end = min(len(previous), len(word))
                while prefix < end and previous[prefix] == word[prefix]:
                    prefix += 1
                suffix = word[prefix:]
                compressed.write(bytes((prefix, len(suffix))) + suffix)
                previous = word
        print(f"{locale}: {len(forms):,} forme lessicali")


if __name__ == "__main__":
    main()
