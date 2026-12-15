"""Small, anonymous Office fixtures. No application automation or network access."""
from struct import pack, pack_into
from zipfile import ZipFile

from docx import Document
from docx.oxml import OxmlElement
from docx.oxml.ns import qn
from openpyxl import Workbook
from openpyxl.chart import BarChart, Reference
from openpyxl.comments import Comment


def compound(streams):
    # Single-directory, single-FAT compound fixture. Pad streams to the regular sector cutoff.
    header = bytearray(512)
    header[:8] = bytes.fromhex('d0cf11e0a1b11ae1')
    pack_into('<5H', header, 24, 62, 3, 0xfffe, 9, 6)
    pack_into('<9i', header, 40, 0, 1, 1, 0, 4096, -2, 0, -2, 0)
    pack_into('<109i', header, 76, 0, *([-1] * 108))
    fat = [-3, -2]
    directory = bytearray(512)

    def entry(index, name, start, length):
        base = index * 128
        encoded = (name + '\0').encode('utf-16le')
        directory[base:base + len(encoded)] = encoded
        pack_into('<HBBiii', directory, base + 64, len(encoded), 2 if index else 5, 1, -1,
                  index + 1 if 0 < index < len(streams) else -1, -1 if index else 1)
        pack_into('<iQ', directory, base + 116, start, length)

    entry(0, 'Root Entry', -2, 0)
    body = bytearray()
    for index, (name, data) in enumerate(streams.items(), 1):
        assert len(data) <= 4096
        entry(index, name, len(fat), 4096)
        fat.extend([*range(len(fat) + 1, len(fat) + 8), -2])
        body.extend(data.ljust(4096, b'\0'))
    return header + pack('<128i', *fat, *([-1] * (128 - len(fat)))) + directory + body


def legacy(repo, updated):
    value = 25 if updated else 12
    text = f'设计说明\r目标值 {value}\r'
    data = bytearray(1024)
    pack_into('<HH', data, 0, 0xa5ec, 0xc1)
    pack_into('<H', data, 10, 0x204)
    pack_into('<I', data, 76, len(text))
    pieces = pack('<BIIIHIH', 2, 16, 0, len(text), 0, 1024, 0)
    pack_into('<II', data, 418, 0, len(pieces))
    data.extend(text.encode('utf-16le'))
    (repo / 'legacy.doc').write_bytes(compound({'WordDocument': data, '1Table': pieces}))
    if updated:
        pack_into('<H', data, 10, 0x304)
        (repo / 'locked.doc').write_bytes(compound({'WordDocument': data, '1Table': pieces}))

    def record(kind, content=b''):
        return pack('<HH', kind, len(content)) + content

    def bof(kind):
        return record(0x809, pack('<HHHHII', 0x600, kind, 3515, 1996, 0, 6))

    name = '参数'.encode('utf-16le')
    shared = record(0xfc, pack('<IIHB', 1, 1, 2, 1) + '目标'.encode('utf-16le'))
    offset = len(bof(5)) + 12 + len(name) + len(shared) + 4
    globals_ = bof(5) + record(0x85, pack('<IBBBB', offset, 0, 0, 2, 1) + name) + shared + record(10)
    sheet = bof(16) + record(0xfd, pack('<HHHI', 0, 0, 0, 0))
    sheet += record(0x203, pack('<HHHd', 0, 1, 0, value))
    sheet += record(0x27e, pack('<HHHi', 1, 1, 0, (value << 2) | 2))
    sheet += record(6, pack('<HHHdHIHBH', 2, 1, 0, value, 0, 0, 3, 0x1e, value)) + record(10)
    (repo / 'legacy.xls').write_bytes(compound({'Workbook': globals_ + sheet}))


def annotations(repo, updated):
    value = '复核通过' if updated else '待复核'
    document = Document()
    run = document.add_paragraph().add_run('规格要求')
    document.add_comment(run, text=value, author='Demo', initials='D')
    paragraph = document.add_paragraph('记录')
    revision = OxmlElement('w:ins')
    revision.set(qn('w:id'), '1')
    revision.set(qn('w:author'), 'Demo')
    run = OxmlElement('w:r')
    text = OxmlElement('w:t')
    text.text = '更新' if updated else '初稿'
    run.append(text)
    revision.append(run)
    paragraph._p.append(revision)
    paragraph = document.add_paragraph('公式')
    math = OxmlElement('m:oMath')
    run = OxmlElement('m:r')
    text = OxmlElement('m:t')
    text.text = 'x+2' if updated else 'x+1'
    run.append(text)
    math.append(run)
    paragraph._p.append(math)
    document.save(repo / 'review.docx')

    book = Workbook()
    sheet = book.active
    sheet.title = '项目'
    sheet['A1'] = '标注'
    sheet['A1'].comment = Comment(value, 'Demo')
    sheet['B1'] = 12
    chart = BarChart()
    chart.title = value
    chart.add_data(Reference(sheet, min_col=2, min_row=1, max_row=1))
    sheet.add_chart(chart, 'A3')
    book.save(repo / 'review.xlsx')
    with ZipFile(repo / 'review.xlsx') as source, ZipFile(repo / 'thread.xlsx', 'w') as out:
        for part in source.namelist():
            data = source.read(part)
            if part in ('xl/_rels/workbook.xml.rels', 'xl/worksheets/_rels/sheet1.xml.rels'):
                kind, target = ('person', '/xl/persons/person.xml') if 'workbook' in part else (
                    'threadedComment', '/xl/threadedComments/thread.xml')
                link = f'<Relationship Id="rExtra" Type="urn:sample/{kind}" Target="{target}"/>'
                data = data.replace(b'</Relationships>', link.encode() + b'</Relationships>')
            out.writestr(part, data)
        out.writestr('xl/persons/person.xml', '<personList><person id="1" displayName="Demo"/></personList>')
        reply = '新回复' if updated else '初始回复'
        out.writestr('xl/threadedComments/thread.xml',
                     f'<ThreadedComments><threadedComment ref="A1" personId="1"><text>{reply}</text>'
                     '</threadedComment></ThreadedComments>')
