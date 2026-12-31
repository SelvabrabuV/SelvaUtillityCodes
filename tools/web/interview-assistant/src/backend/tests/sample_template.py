"""Builds samples/sample-assessment-matrix.xlsx, a synthetic workbook with the same layout
as the interviewer's matrix, filled for an invented earlier candidate."""
from pathlib import Path

from openpyxl import Workbook
from openpyxl.styles import Alignment, Border, Font, PatternFill, Side

ROWS = {
    9: "Skill", 10: "Functional Modules", 11: "Sales Cloud", 12: "Service Cloud", 13: "Community Cloud", 14: "Marketing Cloud", 15: "Commerce Cloud", 16: "CPQ", 17: "Billing",
    18: "Financial Service Cloud", 19: "Field Service", 20: "Health Cloud / Clinical Data Model", 21: "Health Cloud Appointment Management", 22: "Wearable integration",
    23: "Technical Modules", 24: "Chat – Live Agent", 25: "CTI", 26: "Einstein", 27: "Mulesoft", 28: "Tableau", 29: "Integrations", 30: "Technical Skills", 31: "Lightning Components",
    32: "LWC", 33: "Hands On Exercise", 34: "UI/UX", 35: "Visual Force", 36: "Apex", 37: "Hands On Exercise", 38: "Batch Apex", 39: "Data Migration & tools", 40: "DevOps tools",
    41: "Code migration", 42: "Release management", 46: "Soft Skills", 47: "Communication", 48: "Clear thinking", 49: "Problem solving", 50: "Team spirit", 51: "Team Management",
}


def build(path: Path) -> Path:
    wb = Workbook()
    ws = wb.active
    ws.title = "Sheet1"
    for m in ("A1:C1", "B2:C2", "A6:A7", "B6:B7", "A53:C54", "B55:C55", "B57:C57"):
        ws.merge_cells(m)
    for c, w in zip("ABC", (43.3, 36.2, 62.4)):
        ws.column_dimensions[c].width = w
    ws["A1"], ws["A2"], ws["B2"] = "Assessment Matrix", "Candidate Name: Previous Person", "Total Experience: 9 years"
    ws["A3"], ws["B3"], ws["A5"] = "Position Interviewed For:", "Role of the previous person", "Interview Date: 01-Jan-2020"
    ws["C6"] = "Rating : 1 to 5"
    thin = Side(style="thin", color="999999")
    for r, label in ROWS.items():
        a, b, c = ws.cell(r, 1, label), ws.cell(r, 2), ws.cell(r, 3)
        head = r in (9, 10, 23, 30, 46)
        for x in (a, b, c):
            x.border = Border(left=thin, right=thin, top=thin, bottom=thin)
            x.alignment = Alignment(wrap_text=True, vertical="top")
            if head:
                x.font, x.fill = Font(bold=True), PatternFill("solid", fgColor="D9E2F3")
        if not head:
            b.value, c.value = 4, "Comment about the previous person"
    ws["B9"], ws["C9"] = "Rating", "Comments"
    ws["A44"], ws["B44"] = "Average of technical ratings", "=AVERAGE(B31:B42)"
    ws["A52"], ws["B52"] = "Overall Feedback", "Overall Rating: 2/5"
    ws["A53"] = "Feedback about the previous person"
    ws["A55"], ws["B55"], ws["A57"], ws["B57"] = "Decision", "Rejected", "Interview Panel", "Someone"
    ws.row_dimensions[53].height = 90
    wb.create_sheet("Guide")["A1"] = "1 = no knowledge, 5 = expert"
    wb.save(path)
    return path


if __name__ == "__main__":
    print(build(Path(__file__).resolve().parents[3] / "samples" / "sample-assessment-matrix.xlsx"))
