from pathlib import Path
import re

root = Path(__file__).resolve().parents[1]
path = root / 'work/cedi-current-inner.html'
source = path.read_text()
block = '// article-template-start\n' + (root / 'work/article-template.js').read_text() + '\n// article-template-end'
if '// article-template-start' in source:
    source = re.sub(r'// article-template-start[\s\S]*?// article-template-end', lambda _: block, source, count=1)
else:
    source = source.replace('function installArticleProperties(){', block + '\nfunction installArticleProperties(){', 1)
    source = source.replace('installArticleProperties();', 'installArticleProperties();\ninstallArticleTemplateImport();', 1)
path.write_text(source)
