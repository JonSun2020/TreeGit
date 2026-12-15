"""Windows smoke test after dotnet build src/SourceGit.csproj (python-docx >= 1.2, openpyxl, Pillow)."""
import os
import shutil
import subprocess
import tempfile
import uuid
import zipfile
from pathlib import Path

from docx import Document
from openpyxl import Workbook
from openpyxl.styles import Font
from PIL import Image
from office_samples import annotations, legacy


ROOT = Path(__file__).resolve().parents[1]
BIN = ROOT / 'src/bin/Debug/net10.0'


def fixtures(repo, git, env):
    def run(*args):
        subprocess.run([git, '-c', 'user.name=Demo', '-c', 'user.email=demo@example.invalid', *args],
                       cwd=repo, env=env, check=True, timeout=15)

    def word(value):
        document = Document()
        document.add_paragraph('参数').add_run(value)
        document.add_paragraph('固定')
        document.add_table(rows=1, cols=1).cell(0, 0).text = value
        document.save(repo / 'demo.docx')

    def excel(n):
        book = Workbook()
        book.active.title = '参数'
        book.active['AA10'] = '内容' + str(n)
        book.active['A2'] = n
        book.create_sheet('汇总')['C3'] = '=A1+' + str(n)
        book.save(repo / 'raw.xlsx')
        with zipfile.ZipFile(repo / 'raw.xlsx') as source, zipfile.ZipFile(repo / 'demo.xlsx', 'w') as output:
            for entry in source.namelist():
                data = source.read(entry)
                if entry == 'xl/worksheets/sheet2.xml':
                    data = data.replace(b'<v></v>', f'<v>{n+1}</v>'.encode())
                output.writestr(entry, data)

    def details(updated):
        document = Document()
        for i in range(1, 14):
            document.add_paragraph('第 %02d 段 · ' % i + ('更新说明' if updated and i == 7 else '说明文字'))
        document.save(repo / 'context.docx')
        document = Document()
        run_text = document.add_paragraph().add_run('产品示意图')
        if updated:
            run_text.bold = True
        picture = repo / 'sample.png'
        Image.new('RGB', (180, 75), '#008074' if updated else '#325593').save(picture)
        document.add_picture(str(picture))
        document.save(repo / 'details.docx')
        document = Document()
        document.add_paragraph('开头')
        if not updated:
            document.add_picture(str(picture))
        document.add_paragraph('中间')
        if updated:
            document.add_picture(str(picture))
        document.add_paragraph('结尾')
        document.save(repo / 'moves.docx')
        document = Document()
        for i in range(1, 30):
            document.add_paragraph(str(i) + ('!' if updated and i in (4, 6, 24) else '.'))
        document.save(repo / 'ranges.docx')
        book = Workbook()
        sheet = book.active
        sheet.title = '物料清单'
        sheet.append(['编号', '名称', '数量'])
        for i in range(1, 14):
            sheet.append([f'P-{i:02}', '元件' + str(i), 9 if updated and i == 7 else 2])
        if updated:
            sheet.insert_rows(8)
            sheet['A8'], sheet['B8'], sheet['C8'] = 'P-NEW', '新增元件', 1
            sheet.insert_cols(2)
            sheet['B1'] = '备注'
            sheet['C9'].font = Font(bold=True)
        other = book.create_sheet('其他')
        other['A1'] = '保持不变'
        book.save(repo / 'align.xlsx')
        book = Workbook()
        sheet = book.active
        for i in range(1, 14):
            sheet.append([f'P-{i:02}', 9 if updated and i == 7 else 2])
        book.save(repo / 'rows.xlsx')
        book = Workbook()
        for i in range(1, 26):
            book.active.append([f'R{i}C{j}' for j in range(1, 31)])
        if updated:
            book.active['A1'] = '新版'
            book.active['AD24'] = '新版'
        book.save(repo / 'wide.xlsx')

    run('init', '-q')
    for updated in (False, True):
        legacy(repo, updated)
        annotations(repo, updated)
        if not updated:
            run('add', 'legacy.doc', 'legacy.xls', 'review.docx', 'review.xlsx', 'thread.xlsx')
    details(False)
    run('add', 'details.docx', 'context.docx', 'align.xlsx', 'rows.xlsx', 'wide.xlsx', 'moves.docx', 'ranges.docx')
    details(True)
    word('一')
    excel(1)
    run('add', 'demo.docx', 'demo.xlsx')
    run('commit', '-qm', 'first')
    word('二')
    run('add', 'demo.docx')
    run('commit', '-qm', 'second')
    word('三')
    run('add', 'demo.docx')
    shutil.copyfile(repo / 'demo.docx', repo / 'deleted.docx')
    run('add', 'deleted.docx')
    (repo / 'deleted.docx').unlink()
    (repo / 'bad-old.docx').write_bytes(b'corrupt')
    run('add', 'bad-old.docx')
    shutil.copyfile(repo / 'demo.docx', repo / 'bad-old.docx')
    word('四')
    excel(2)
    (repo / 'broken.docx').write_bytes(b'broken')
    (repo / 'empty.xlsx').touch()
    # Header and stream markers only. No password or real Office file involved.
    (repo / 'encrypted.docx').write_bytes(bytes.fromhex('D0CF11E0A1B11AE1') +
                                          'EncryptedPackage\0EncryptionInfo\0'.encode('utf-16le'))
    with zipfile.ZipFile(repo / 'long.docx', 'w') as archive:
        archive.writestr('word/document.xml', '<document><body><p><t>' + 'a' * 65537 + '</t></p></body></document>')
    with zipfile.ZipFile(repo / 'truncated.docx', 'w') as archive:
        archive.writestr('word/document.xml', '<document><body><p><t>partial</t></p></body>')
    with zipfile.ZipFile(repo / 'limit.docx', 'w', zipfile.ZIP_DEFLATED) as archive:
        with archive.open('word/document.xml', 'w') as part:
            for _ in range(25):
                part.write(b' ' * 1048576)
    with (repo / 'large.xlsx').open('wb') as stream:
        stream.truncate(32 * 1024 * 1024 + 1)


def main():
    dot = Path(os.environ['DOTNET_ROOT'])
    git = shutil.which('git')
    compiler = max((dot / 'sdk').glob('10.*/Roslyn/bincore/csc.dll'), key=lambda p: p.stat().st_mtime)
    refs = max((dot / 'packs/Microsoft.NETCore.App.Ref').glob('10.*/ref/net10.0'))
    probe = BIN / ('OfficeProbe-' + uuid.uuid4().hex + '.dll')
    with tempfile.TemporaryDirectory(prefix='treegit-office-') as temp:
        repo = Path(temp)
        env = {k: v for k, v in os.environ.items() if not k.startswith('GIT_')}
        env.update(GIT_CONFIG_NOSYSTEM='1', GIT_CONFIG_GLOBAL=str(repo / 'empty.config'), TEMP=temp, TMP=temp)
        try:
            references = [*refs.glob('*.dll'), *BIN.glob('Avalonia*.dll'), BIN / 'SourceGit.dll']
            subprocess.run([dot / 'dotnet.exe', compiler, '-nologo', '-nowarn:1701', '-target:exe', '-out:' + str(probe),
                            *['-r:' + str(p) for p in references], ROOT / 'tests/OfficeDiffProbe.cs'],
                           check=True, timeout=45, env=env)
            fixtures(repo, git, env)
            result = subprocess.run([dot / 'dotnet.exe', 'exec', '--depsfile', BIN / 'SourceGit.deps.json',
                                     '--runtimeconfig', BIN / 'SourceGit.runtimeconfig.json', probe,
                                     git, ROOT / 'src/Resources/Locales/zh_CN.axaml', repo],
                                    env=env, timeout=70, cwd=repo, stdout=subprocess.PIPE)
            print(result.stdout.decode('utf-8', errors='replace'))
            result.check_returncode()
            assert result.stdout.count(b'PASS ') == 65
        finally:
            probe.unlink(missing_ok=True)


if __name__ == '__main__':
    main()
