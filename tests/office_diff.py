"""Windows smoke test after dotnet build src/SourceGit.csproj (python-docx >= 1.2, openpyxl, Pillow)."""
import argparse
import json
import os
import re
import shutil
import subprocess
import tempfile
import uuid
import zipfile
from pathlib import Path

from docx import Document
from openpyxl import Workbook
from docx.shared import RGBColor, Pt, Inches
from openpyxl.styles import Font, PatternFill, Alignment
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
        run_text = document.add_paragraph('图 1　').add_run('产品示意图')
        if updated:
            run_text.bold = True
            run_text.font.color.rgb = RGBColor.from_string('155AC6')
            run_text.font.size = Pt(16)
            run_text.underline = True
        picture = repo / 'sample.png'
        Image.new('RGB', (180, 75), '#008074' if updated else '#325593').save(picture)
        document.add_picture(str(picture))
        document.save(repo / 'details.docx')
        document = Document()
        document.add_paragraph('项目概览', style='Heading 1' if updated else 'Normal')
        document.save(repo / 'heading.docx')
        document = Document()
        section = document.sections[0]
        section.page_width = Inches(8 if updated else 7)
        section.page_height = Inches(10 if updated else 9)
        section.left_margin = section.right_margin = Inches(.5)
        section.top_margin = section.bottom_margin = Inches(.5)
        document.add_heading('装配记录', 1)
        document.add_paragraph('完成设备安装后，检查设备状态。')
        table = document.add_table(rows=2, cols=2)
        for n, row in enumerate(table.rows):
            row.height = Pt(24)
            row.cells[0].width = Inches(1.5)
            row.cells[1].width = Inches(3.5 if updated else 3)
            row.cells[0].text = ['项目', '指示灯'][n]
            row.cells[1].text = ['检查结果', '常亮' if updated else '闪烁'][n]
        document.save(repo / 'paper.docx')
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
            sheet['C9'].font = Font(bold=True, color='065F46')
            sheet['C9'].fill = PatternFill('solid', fgColor='A7F3D0')
            sheet['C9'].alignment = Alignment(horizontal='center')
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
        book = Workbook()
        sheet = book.active
        sheet.title = '工序'
        sheet.append(['编号', '工序说明', '检查项目', '检查方法', '备注'])
        sheet.append(['P-01', '安装前请确认' + ('蓝色' if updated else '红色') + '指示灯常亮，检查接头是否牢固，再等待' + ('30' if updated else '15') + '秒后记录测试结果并关闭设备。', '接头', '目视', '正常'])
        sheet.column_dimensions['A'].width = 11
        sheet.column_dimensions['B'].width = 22 if updated else 18
        sheet.column_dimensions['C'].width = 17
        sheet.column_dimensions['D'].width = 20
        sheet.row_dimensions[2].height = 36 if updated else 24
        book.save(repo / 'detail.xlsx')
        book = Workbook()
        sheet = book.active
        sheet.title = '验收'
        for i in range(1, 61):
            if i == 32:
                continue
            sheet.cell(i, 1, f'样品-{i:02}')
            sheet.cell(i, 2, '新值' if updated and i in (3, 47) else '原值')
            sheet.cell(i, 3, 10)
            if updated:
                sheet.cell(i, 3).alignment = Alignment(horizontal='general')
        sheet.row_dimensions[19].height = 39 if updated else 18
        if updated:
            sheet.row_dimensions[32].height = 30
        book.save(repo / 'raw-navigation.xlsx')
        with zipfile.ZipFile(repo / 'raw-navigation.xlsx') as source, zipfile.ZipFile(repo / 'navigation.xlsx', 'w') as output:
            for entry in source.namelist():
                data = source.read(entry)
                if updated and entry == 'xl/worksheets/sheet1.xml':
                    data = data.replace(b'<v>10</v>', b'<v>10.0</v>')
                    data = data.replace(b'</sheetData>', b'<row r="61"><c r="D61" s="0"/></row></sheetData>')
                output.writestr(entry, data)
        book = Workbook()
        if updated:
            book.active.row_dimensions[12].height = 45
        book.save(repo / 'empty-row.xlsx')
        book = Workbook()
        if updated:
            book.active.column_dimensions['F'].width = 22
        book.save(repo / 'empty-column.xlsx')
        book = Workbook()
        book.active['A1'] = '固定'
        book.active['C1'] = '新版' if updated else '原版'
        book.active.column_dimensions['B'].width = 18 if updated else 10
        book.save(repo / 'blank-middle.xlsx')
        book = Workbook()
        book.active.title = '进度'
        book.active.append(['项目', '完成度'])
        book.active.append(['安装', 0.75])
        if updated:
            book.active['B2'].number_format = '0.00%'
            book.active['B2'].fill = PatternFill('solid', fgColor='FFE699')
        book.save(repo / 'percent.xlsx')

        from openpyxl.drawing.image import Image as Embedded
        from openpyxl.drawing.spreadsheet_drawing import AbsoluteAnchor, TwoCellAnchor, AnchorMarker
        from openpyxl.drawing.xdr import XDRPoint2D, XDRPositiveSize2D
        from openpyxl.utils.units import pixels_to_EMU as emu
        book = Workbook()
        sheet = book.active
        sheet.title = '插图'
        sheet['A1'] = '样品照片'
        sheet.column_dimensions['A'].width = 12
        sheet.row_dimensions[1].height = 24
        def insert(color, anchor, width=125, height=64):
            source = repo / (color + '.png')
            Image.new('RGB', (125, 64), '#' + color).save(source)
            picture = Embedded(source)
            picture.width, picture.height = width, height
            sheet.add_image(picture, anchor)
        insert('008074' if updated else '325593', 'A2')
        insert('BD8538', 'C8' if updated else 'B7', 160 if updated else 125)
        insert('4B9266' if updated else 'AD5353', 'D15' if updated else 'A13')
        insert('6962AC', TwoCellAnchor(_from=AnchorMarker(col=3, row=1, colOff=emu(4)),
                                       to=AnchorMarker(col=5, row=4 if updated else 3)))
        insert('626E78', AbsoluteAnchor(pos=XDRPoint2D(emu(12), emu(360)),
                                        ext=XDRPositiveSize2D(emu(110), emu(52))))
        insert('882288', 'Q45' if updated else 'P44')
        book.save(repo / 'photos.xlsx')
        book = Workbook()
        sheet = book.active
        sheet.title = '记录'
        sheet['A1'] = '样品'
        insert('325593', 'B2')
        sheet['A15'] = '完成' if updated else '待确认'
        sheet = book.create_sheet('附图')
        insert('008074', 'A1')
        book.save(repo / 'shared-pictures.xlsx')
        # Two in-cell pictures with different representations. Use local package parts only.
        book = Workbook()
        sheet = book.active
        sheet['B2'] = '#VALUE!'
        sheet['C4'] = '=_xlfn.DISPIMG("ID_DEMO",1)'
        sheet.row_dimensions[2].height = sheet.row_dimensions[4].height = 36
        sheet.column_dimensions['B'].width = sheet.column_dimensions['C'].width = 16
        book.save(repo / 'cell-base.xlsx')
        with zipfile.ZipFile(repo / 'cell-base.xlsx') as source, zipfile.ZipFile(repo / 'cell-images.xlsx', 'w') as out:
            for part in source.namelist():
                data = source.read(part)
                if part == 'xl/worksheets/sheet1.xml':
                    data = data.replace(b'r="B2"', b'r="B2" vm="1"')
                out.writestr(part, data)
            out.writestr('xl/metadata.xml', '<metadata><metadataTypes><metadataType name="XLRICHVALUE"/></metadataTypes>'
                         '<futureMetadata name="XLRICHVALUE"><bk><extLst><ext><rvb i="0"/></ext></extLst></bk></futureMetadata>'
                         '<valueMetadata><bk><rc t="1" v="0"/></bk></valueMetadata></metadata>')
            out.writestr('xl/richData/rdrichvaluestructure.xml', '<rvStructures><s t="_localImage">'
                         '<k n="_rvRel:LocalImageIdentifier"/></s></rvStructures>')
            out.writestr('xl/richData/rdrichvalue.xml', '<rvData><rv s="0"><v>0</v></rv></rvData>')
            out.writestr('xl/richData/richValueRel.xml', '<richValueRels><rel id="r1"/></richValueRels>')
            out.writestr('xl/cellimages.xml', '<cellImages><cellImage><pic><cNvPr name="ID_DEMO"/>'
                         '<blip embed="r1"/></pic></cellImage></cellImages>')
            for path, target in [('richData/_rels/richValueRel.xml.rels', '../media/a.png'),
                                 ('_rels/cellimages.xml.rels', 'media/a.png')]:
                out.writestr(('/xl/' if updated and path.startswith('richData/') else 'xl/') + path, '<Relationships><Relationship Id="r1" Target="' + target +
                             '" Type="rel/image"/></Relationships>')
            out.write(repo / ('008074.png' if updated else '325593.png'), 'xl/media/a.png')
        with zipfile.ZipFile(repo / 'cell-images.xlsx') as source, zipfile.ZipFile(repo / 'bad-image.xlsx', 'w') as output:
            for part in source.namelist():
                output.writestr(part, b'unreadable' if updated and part.endswith('.png') else source.read(part))

    run('init', '-q')
    for updated in (False, True):
        legacy(repo, updated)
        annotations(repo, updated)
        if not updated:
            run('add', 'legacy.doc', 'legacy.xls', 'review.docx', 'review.xlsx', 'thread.xlsx')
    details(False)
    run('add', 'empty-column.xlsx', 'blank-middle.xlsx')
    run('add', 'details.docx', 'context.docx', 'align.xlsx', 'rows.xlsx', 'wide.xlsx', 'moves.docx', 'ranges.docx', 'percent.xlsx', 'heading.docx', 'detail.xlsx', 'paper.docx', 'navigation.xlsx', 'empty-row.xlsx', 'photos.xlsx', 'cell-images.xlsx', 'bad-image.xlsx', 'shared-pictures.xlsx')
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
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--files', action='store_true')
    parser.add_argument('--result', type=Path)
    args = parser.parse_args()
    pair = args.files
    source = 'FileCompareProbe.cs' if pair else 'OfficeDiffProbe.cs'
    dot = Path(os.environ['DOTNET_ROOT'])
    git = shutil.which('git')
    compiler = max((dot / 'sdk').glob('10.*/Roslyn/bincore/csc.dll'), key=lambda p: p.stat().st_mtime)
    refs = max((dot / 'packs/Microsoft.NETCore.App.Ref').glob('10.*/ref/net10.0'))
    probe = BIN / ('OfficeProbe-' + uuid.uuid4().hex + '.dll')
    # The Windows runner's default TEMP can use an 8.3 alias. Avalonia's
    # storage provider returns the full path, so give the probe the same spelling.
    parent = os.environ.get('RUNNER_TEMP') if os.environ.get('GITHUB_ACTIONS') == 'true' else None
    with tempfile.TemporaryDirectory(prefix='treegit-office-', dir=parent) as temp:
        repo = Path(temp).resolve(strict=True)
        env = {k: v for k, v in os.environ.items() if not k.startswith('GIT_')}
        env.update(GIT_CONFIG_NOSYSTEM='1', GIT_CONFIG_GLOBAL=str(repo / 'empty.config'), TEMP=str(repo), TMP=str(repo))
        try:
            references = [*refs.glob('*.dll'), *BIN.glob('Avalonia*.dll'), BIN / 'CommunityToolkit.Mvvm.dll', BIN / 'SourceGit.dll']
            subprocess.run([dot / 'dotnet.exe', compiler, '-nologo', '-nowarn:1701', '-target:exe', '-out:' + str(probe),
                            *['-r:' + str(p) for p in references], ROOT / 'tests' / source],
                           check=True, timeout=45, env=env)
            if pair:
                from PIL import Image
                for n, label in enumerate(('A', 'B'), 1):
                    folder = repo / label
                    folder.mkdir()
                    (folder / '样例 test.c').write_bytes(('int main() {\n    // 中文\n    return %d;\n}\n' % n).encode('gb2312' if n == 1 else 'utf-8'))
                    (folder / 'wide.txt').write_text('测量值 ' + str(n), encoding='utf-16')
                    book = Workbook()
                    sheet = book.active
                    sheet.title = '验收'
                    for i in range(1, 65):
                        sheet.append([f'项目 {i:02}'] + [i + j for j in range(20)])
                    if n == 2:
                        sheet['B2'] = 91
                        sheet['D32'] = 52
                    book.create_sheet('装配记录与复核结果明细清单及备注')['A1'] = '固定'
                    from openpyxl.drawing.image import Image as Embedded
                    Image.new('RGB', (108, 54), '#325593' if n == 1 else '#008074').save(folder / 'sample.png')
                    sheet.add_image(Embedded(folder / 'sample.png'), 'C5')
                    book.save(folder / 'report.xlsx')
                    (folder / 'firmware.bin').write_bytes(bytes([0, 255, n, 0]))
                    Image.new('RGB', (24, 24), '#123456' if n == 1 else '#008877').save(folder / ('a.png' if n == 1 else 'b.bmp'))
                    annotations(folder, n == 2)
                    legacy(folder, n == 2)
            else:
                fixtures(repo, git, env)
            result = subprocess.run([dot / 'dotnet.exe', 'exec', '--depsfile', BIN / 'SourceGit.deps.json',
                                     '--runtimeconfig', BIN / 'SourceGit.runtimeconfig.json', probe,
                                     git, ROOT / 'src/Resources/Locales/zh_CN.axaml', repo],
                                    env=env, timeout=70, cwd=repo, stdout=subprocess.PIPE)
            print(result.stdout.decode('utf-8', errors='replace'))
            result.check_returncode()
            expected = 59 if pair else 114
            numbers = [int(number) for number in re.findall(rb'(?m)^PASS (\d+) ', result.stdout)]
            if numbers != list(range(1, expected + 1)):
                raise RuntimeError(f'{source} did not complete all {expected} checks in order')
        finally:
            probe.unlink(missing_ok=True)
    if args.result:
        with args.result.open('x', encoding='utf-8') as report:
            json.dump({'probe': source, 'completed': len(numbers)}, report)


if __name__ == '__main__':
    main()
