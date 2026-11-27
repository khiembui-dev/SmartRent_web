"""Optional asset authoring only: python -m pip install reportlab pymupdf.

Normal demo loading uses the committed PDF and does not need these packages.
"""
from pathlib import Path

import pymupdf
from reportlab.lib import colors
from reportlab.lib.pagesizes import A4
from reportlab.lib.styles import ParagraphStyle
from reportlab.pdfbase import pdfmetrics
from reportlab.pdfbase.ttfonts import TTFont
from reportlab.platypus import Paragraph, SimpleDocTemplate, Spacer, Table, TableStyle

root = Path(__file__).resolve().parents[2]
asset = root / "database/demo-assets/hop-dong-minh-hoa.pdf"
asset.parent.mkdir(parents=True, exist_ok=True)
pdfmetrics.registerFont(TTFont("VN", "C:/Windows/Fonts/arial.ttf"))
pdfmetrics.registerFont(TTFont("VNB", "C:/Windows/Fonts/arialbd.ttf"))
base = ParagraphStyle("base", fontName="VN", fontSize=11, leading=18, textColor=colors.HexColor("#20383D"), spaceAfter=12)
heading = ParagraphStyle("heading", parent=base, fontName="VNB", fontSize=22, leading=28, spaceAfter=12)
sub = ParagraphStyle("sub", parent=base, fontName="VNB", fontSize=12, leading=18, spaceAfter=16, textColor=colors.HexColor("#1E5965"))
small = ParagraphStyle("small", parent=base, fontSize=10, leading=16)
doc = SimpleDocTemplate(str(asset), pagesize=A4, rightMargin=48, leftMargin=48, topMargin=48, bottomMargin=48,
                        title="SmartRent - Tài liệu hợp đồng minh họa", author="SmartRent Development")
story = [Paragraph("SMARTRENT", sub), Paragraph("Tệp hợp đồng minh họa", heading),
         Paragraph("DỮ LIỆU MẪU - KHÔNG CÓ GIÁ TRỊ PHÁP LÝ", sub),
         Paragraph("Tệp này đi kèm bộ dữ liệu local <b>DEMO-LARGE-V1</b> để kiểm tra chức năng xem và tải hợp đồng. "
                   "Đây là tài liệu mô phỏng; không chứa chữ ký thật hoặc thông tin của khách thuê hiện có.", base), Spacer(1, 12)]
rows = [("Mã hồ sơ minh họa", "DEMO1-CON001 đến DEMO1-CON030"),
        ("Mục đích", "Phát triển và kiểm tra giao diện SmartRent"),
        ("Các bên", "Tài khoản khách và cơ sở do script tạo mẫu"),
        ("Giá và thời hạn", "Đọc từ dữ liệu hợp đồng trong PostgreSQL"),
        ("Trạng thái ký", "Mô phỏng luồng phần mềm, không phải chữ ký thật")]
table = Table([[Paragraph(k, small), Paragraph(v, small)] for k, v in rows], colWidths=[155, 344])
table.setStyle(TableStyle([("VALIGN", (0, 0), (-1, -1), "TOP"),
                          ("BACKGROUND", (0, 0), (0, -1), colors.HexColor("#EAF2F2")),
                          ("GRID", (0, 0), (-1, -1), 0.5, colors.HexColor("#CBDADB")),
                          ("LEFTPADDING", (0, 0), (-1, -1), 12), ("RIGHTPADDING", (0, 0), (-1, -1), 12),
                          ("TOPPADDING", (0, 0), (-1, -1), 10), ("BOTTOMPADDING", (0, 0), (-1, -1), 6)]))
story += [table, Spacer(1, 24), Paragraph("Lưu ý sử dụng", sub),
          Paragraph("Tài liệu chỉ phục vụ bộ dữ liệu minh họa. Không dùng tệp này làm hợp đồng thực tế, "
                    "biên nhận tiền cọc hoặc chứng từ thanh toán. Các khoản thu mẫu được ghi rõ trong dữ liệu "
                    "PostgreSQL và không phát sinh giao dịch ngân hàng.", base)]


def footer(canvas, document):
    canvas.saveState()
    canvas.setStrokeColor(colors.HexColor("#CBDADB"))
    canvas.line(48, 54, A4[0] - 48, 54)
    canvas.setFont("VN", 9)
    canvas.setFillColor(colors.HexColor("#60777B"))
    canvas.drawString(48, 36, "SmartRent | DEMO-LARGE-V1")
    canvas.drawRightString(A4[0] - 48, 36, f"Trang {document.page}")
    canvas.restoreState()


doc.build(story, onFirstPage=footer, onLaterPages=footer)
review = root / "backend/src/SmartRent.Api/App_Data/tmp/pdfs"
review.mkdir(parents=True, exist_ok=True)
with pymupdf.open(asset) as document:
    assert len(document) == 1
    assert "KHÔNG CÓ GIÁ TRỊ PHÁP LÝ" in document[0].get_text()
    document[0].get_pixmap(matrix=pymupdf.Matrix(1.25, 1.25)).save(review / "hop-dong-minh-hoa.png")
print("Created one-page demo PDF and render for visual review.")
