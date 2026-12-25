#!/usr/bin/env python3
"""Regenerates the Original Xbox metadata fixtures. All game data here is invented.

The column layout mirrors the upstream XBMC4Gamers workbook and the table layout mirrors
what the C# client on `main` expects from MobCat's database.

Run from this directory: python3 generate.py
"""

import os
import sqlite3
import zipfile
from xml.sax.saxutils import escape

MAIN = "http://schemas.openxmlformats.org/spreadsheetml/2006/main"
OFFICE = "http://schemas.openxmlformats.org/officeDocument/2006/relationships"
PACKAGE = "http://schemas.openxmlformats.org/package/2006/relationships"

HEADERS = [
    "title", "developer", "publisher", "features_general", "features_online", "esrb",
    "esrb_descriptors", "genre", "release_date", "rating", "platform", "exclusive",
    "titleid", "overview",
]


def game(title, developer, publisher, genre, released, titleid, overview):
    return [title, developer, publisher, "", "", "", "", genre, released, "", "Xbox", "",
            titleid, overview]


NTSC = [
    game("The Fixture Quest (USA)", "Fixture Studio", "Fixture Publishing",
         "Action", "02 Mar 2003", "54530001", "An invented synopsis for tests."),
    game("Sample Racer", "Sample Works", "", "Racing", "11 Nov 2004", "54530002",
         "Another invented synopsis."),
]
PAL = [
    game("Fixture Quest", "", "Other Publisher", "", "", "54530001", "A later duplicate."),
]


def column(index):
    return chr(ord("A") + index)


def sheet(rows, shared):
    def cell(row_number, index, value):
        reference = f"{column(index)}{row_number}"
        if value == "":
            return f'<c r="{reference}"/>'
        if value not in shared:
            shared.append(value)
        return f'<c r="{reference}" t="s"><v>{shared.index(value)}</v></c>'

    body = "".join(
        f'<row r="{number}">' + "".join(cell(number, i, v) for i, v in enumerate(row)) + "</row>"
        for number, row in enumerate(rows, start=1)
    )
    return f'<worksheet xmlns="{MAIN}"><sheetData>{body}</sheetData></worksheet>'


def workbook_parts(headers):
    shared = []
    sheets = [sheet([headers] + NTSC, shared), sheet([headers] + PAL, shared)]
    parts = {
        "[Content_Types].xml":
            '<Types xmlns="http://schemas.openxmlformats.org/package/2006/content-types"/>',
        "xl/workbook.xml":
            f'<workbook xmlns="{MAIN}" xmlns:r="{OFFICE}"><sheets>'
            '<sheet name="NTSC" sheetId="1" r:id="rId1"/>'
            '<sheet name="PAL" sheetId="2" r:id="rId2"/>'
            "</sheets></workbook>",
        "xl/_rels/workbook.xml.rels":
            f'<Relationships xmlns="{PACKAGE}">' + "".join(
                f'<Relationship Id="rId{i}" Type="{OFFICE}/worksheet" '
                f'Target="worksheets/sheet{i}.xml"/>' for i in (1, 2)
            ) + "</Relationships>",
    }
    for number, xml in enumerate(sheets, start=1):
        parts[f"xl/worksheets/sheet{number}.xml"] = xml
    parts["xl/sharedStrings.xml"] = (
        f'<sst xmlns="{MAIN}">'
        + "".join(f"<si><t>{escape(value)}</t></si>" for value in shared)
        + "</sst>"
    )
    return parts


def write_zip(path, parts):
    with zipfile.ZipFile(path, "w") as archive:
        for name, text in parts.items():
            info = zipfile.ZipInfo(name, date_time=(2026, 1, 1, 0, 0, 0))
            info.compress_type = zipfile.ZIP_DEFLATED
            archive.writestr(info, text)


def write_database(path, create, rows):
    if os.path.exists(path):
        os.remove(path)
    connection = sqlite3.connect(path)
    connection.execute("PRAGMA page_size = 1024")
    connection.execute(create)
    connection.executemany("INSERT INTO TitleIDs VALUES (?, ?, ?)", rows)
    connection.commit()
    connection.close()


write_zip("synopsis_valid.xlsx", workbook_parts(HEADERS))

# Upstream renames the description column.
write_zip("synopsis_changed_schema.xlsx",
          workbook_parts([h if h != "overview" else "blurb" for h in HEADERS]))

# A truncated download.
with open("synopsis_valid.xlsx", "rb") as source:
    data = source.read()
with open("synopsis_corrupt.xlsx", "wb") as target:
    target.write(data[: len(data) // 2])

# Small on disk, but one part expands past the 32 MiB XML limit.
oversized = workbook_parts(HEADERS)
oversized["xl/worksheets/sheet1.xml"] = oversized["xl/worksheets/sheet1.xml"].replace(
    "</sheetData>", "</sheetData>" + " " * (33 * 1024 * 1024))
write_zip("synopsis_oversized.xlsx", oversized)

write_database(
    "mobcat_valid.db",
    "CREATE TABLE TitleIDs (TitleID TEXT, Full_Name TEXT, Publisher TEXT)",
    [
        ("54530001", "Demo Disc (USA)", "Demo Publisher"),
        ("54530001", "Fixture Quest (USA) (En,Fr)", "MobCat Publisher"),
        ("0x54530001", "Fixture Quest (Europe) (Rev 1)", "MobCat Publisher"),
        ("54530002", "Sample Racer (World)", "Racer Publisher"),
        ("54530003", "Unlisted Game", "Lone Publisher"),
    ],
)
write_database(
    "mobcat_changed_schema.db",
    "CREATE TABLE TitleIDs (TitleID TEXT, Label TEXT, Publisher TEXT)",
    [("54530001", "Fixture Quest", "MobCat Publisher")],
)
