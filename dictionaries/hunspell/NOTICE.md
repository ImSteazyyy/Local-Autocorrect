# Hunspell dictionaries

[Source at LibreOffice commit 79195b0](https://github.com/LibreOffice/dictionaries/tree/79195b017e6d70151337856c59e7d13d311d6630)

- Italian uses Italian Language Extension 5.1.1 from LibreItalia, Marina Latini, and contributors under GNU GPL version 3. See [license and credits](source/README_it_IT.txt).
- English uses SCOWL's en_US dictionary 2020.12.07. The SCOWL and Ispell terms apply to their respective contributions. See [license and credits](source/README_en_US.txt).
- French uses Grammalecte 7.7 under MPL 2.0. See [credits and variant notes](source/fr/README_dict_fr.txt) and the [MPL text](source/fr/MPL-2.0.txt).
- Spanish uses the RLA-ES Spain, Mexico and Argentina dictionaries (the GPL version 3 license option). See [credits](source/es/README_hunspell_es.txt), [upstream license choices](source/es/LICENSE.md) and the [GPL text](source/es/GPLv3.txt).
- To regenerate the independent French and Spanish catalogs, run `python expand-additional.py --output <empty-directory>`. This bounded generator includes single affixes, selected prefix/suffix combinations and one continuation step. Full Hunspell rules for compounds, circumfixes, and arbitrary continuation chains are outside the generated catalogs.
- The separate `.lex.gz` catalogs are derived from those resources and retain their terms. To regenerate them, run `python expand.py --output <empty-directory>` from this directory using the original files in `source`.
- Expansion includes lemmas and single prefixes and suffixes in Italian. English also includes cross-compatible affixes. The generator normalizes casing and apostrophes and omits multiword entries, compound-only forms, and numeric compounds. Accepted forms preserve valid words and inform language detection. Correction ranks candidates using the separate frequency index.
