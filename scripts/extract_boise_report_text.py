"""Extract the text layer of the original IDWR Boise River (WD63) report PDFs into the legacy archive.

For every "<year>-boise-storage-report.pdf" / "<year>-boise-wr-accounting-report.pdf" in the source folder, writes
<data_dir>/<year>/<same name>.txt (pages separated by form feeds). The storage report text is the input to
`--replay-storage`; the original PDFs are left untouched.

Requires pypdfium2 (pip install pypdfium2).

Usage: python extract_boise_report_text.py <pdf_folder> <data_dir>
   e.g. python extract_boise_report_text.py "C:/Users/me/Desktop/IDWR_WD01_Reports/BoiseRiver" "D:/Data/BoiseRiver"
"""
import os
import re
import sys

import pypdfium2 as pdfium


def main(pdf_dir: str, data_dir: str) -> None:
    for name in sorted(os.listdir(pdf_dir)):
        m = re.match(r"^(\d{4})-boise-(storage-report|wr-accounting-report)\.pdf$", name, re.IGNORECASE)
        if not m:
            continue
        year_dir = os.path.join(data_dir, m.group(1))
        os.makedirs(year_dir, exist_ok=True)
        pdf = pdfium.PdfDocument(os.path.join(pdf_dir, name))
        pages = [pdf[i].get_textpage().get_text_range() for i in range(len(pdf))]
        out = os.path.join(year_dir, name + ".txt")
        with open(out, "w", encoding="utf-8") as f:
            f.write("\n\f\n".join(p.replace("\r\n", "\n").replace("\r", "\n") for p in pages))
        print(f"{name:45} {len(pages):4} pages -> {out}")


if __name__ == "__main__":
    if len(sys.argv) != 3:
        sys.exit(__doc__)
    main(sys.argv[1], sys.argv[2])
