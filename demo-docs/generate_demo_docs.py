"""
Generates the fictional demo document set in this folder.

    python generate_demo_docs.py            # writes the files next to this script

Everything here is FICTIONAL: Harbor Point Mutual, Lakeshore Analytics, the people, addresses,
policy numbers and amounts are invented for demonstrating the RAG app. Phone numbers use the
reserved 555-01xx range and web addresses use the reserved .example domain.

The documents share people, plans and figures on purpose, so questions can span several files.
One later notice changes an earlier figure (the auto collision deductible), which is a good
test of whether answers notice the update and cite the right source.

Requires: python-docx, fpdf2.  PDFs use Arial from C:\\Windows\\Fonts (Windows).
"""
import os
import sys
from docx import Document
from docx.shared import Pt, RGBColor
from fpdf import FPDF
from fpdf.fonts import FontFace

OUT = os.path.dirname(os.path.abspath(__file__))

# ─── Shared fictional facts ──────────────────────────────────────────────────
INSURER = "Harbor Point Mutual Insurance Company"
INSURER_SHORT = "Harbor Point Mutual"
INSURER_ADDR = "1200 Lighthouse Avenue, Suite 400, Portland, ME 04101"
CLAIMS_PHONE = "1-800-555-0142"
SERVICE_PHONE = "1-800-555-0187"
FRAUD_PHONE = "1-800-555-0199"
WEB = "www.harborpoint-mutual.example"
PORTAL = "MyHarborPoint"
EMPLOYER = "Lakeshore Analytics, Inc."
INSUREDS = "Jordan Rivera and Sam Rivera"
HOME_ADDR = "48 Maple Ridge Lane, Westbrook, ME 04092"
AGENT = "Coastal Shield Agency (agent: Dana Whitfield, 207-555-0163)"
AUTO_POLICY = "HPM-AU-2026-04187"
HOME_POLICY = "HPM-HO-2026-11873"
DISCLAIMER = ("FICTIONAL SAMPLE DOCUMENT created for demonstrating a document Q&A application. "
              "Harbor Point Mutual, Lakeshore Analytics and all people, addresses and numbers are invented.")

FONT_DIR = r"C:\Windows\Fonts"


# ═══ PDF helpers ═════════════════════════════════════════════════════════════

class PdfDoc(FPDF):
    def __init__(self, header_text):
        super().__init__(format="Letter")
        self.header_text = header_text
        self.add_font("Arial", "", os.path.join(FONT_DIR, "arial.ttf"))
        self.add_font("Arial", "B", os.path.join(FONT_DIR, "arialbd.ttf"))
        self.add_font("Arial", "I", os.path.join(FONT_DIR, "ariali.ttf"))
        self.set_auto_page_break(True, margin=20)
        self.set_margins(18, 18, 18)
        self.add_page()

    def header(self):
        self.set_font("Arial", "", 8)
        self.set_text_color(110, 110, 110)
        self.cell(0, 5, self.header_text, new_x="LMARGIN", new_y="NEXT")
        self.ln(2)
        self.set_text_color(0, 0, 0)

    def footer(self):
        self.set_y(-15)
        self.set_font("Arial", "I", 7)
        self.set_text_color(120, 120, 120)
        self.multi_cell(0, 3.5, f"{DISCLAIMER}   Page {self.page_no()} of {{nb}}", align="C")
        self.set_text_color(0, 0, 0)

    def doc_title(self, text, subtitle=None):
        self.set_font("Arial", "B", 16)
        self.multi_cell(0, 8, text, new_x="LMARGIN", new_y="NEXT")
        if subtitle:
            self.set_font("Arial", "", 10)
            self.set_text_color(70, 70, 70)
            self.multi_cell(0, 5, subtitle, new_x="LMARGIN", new_y="NEXT")
            self.set_text_color(0, 0, 0)
        self.ln(3)

    def h2(self, text):
        self.ln(2)
        self.set_font("Arial", "B", 12)
        self.set_text_color(20, 60, 120)
        self.multi_cell(0, 6.5, text, new_x="LMARGIN", new_y="NEXT")
        self.set_text_color(0, 0, 0)
        self.ln(1)

    def para(self, text):
        self.set_font("Arial", "", 10)
        self.multi_cell(0, 5.2, text, new_x="LMARGIN", new_y="NEXT")
        self.ln(1.5)

    def bullets(self, items):
        self.set_font("Arial", "", 10)
        for item in items:
            self.set_x(self.l_margin + 3)
            self.multi_cell(0, 5.2, f"\u2022  {item}", new_x="LMARGIN", new_y="NEXT")
        self.ln(1.5)

    def table(self, rows, widths, align=None):
        self.set_font("Arial", "", 9)
        with super().table(col_widths=widths, text_align=align or "LEFT", line_height=5.2,
                           headings_style=FontFace(emphasis="BOLD", fill_color=(225, 232, 242)),
                           padding=1.2) as t:
            for row in rows:
                r = t.row()
                for cell in row:
                    r.cell(str(cell))
        self.ln(3)

    def save(self, name):
        path = os.path.join(OUT, name)
        self.output(path)
        return path


# ═══ DOCX helpers ════════════════════════════════════════════════════════════

def new_docx(title, subtitle):
    doc = Document()
    style = doc.styles["Normal"]
    style.font.name = "Calibri"
    style.font.size = Pt(10.5)
    note = doc.add_paragraph()
    run = note.add_run(DISCLAIMER)
    run.italic = True
    run.font.size = Pt(8)
    run.font.color.rgb = RGBColor(0x77, 0x77, 0x77)
    doc.add_heading(title, level=0)
    doc.add_paragraph(subtitle)
    doc.sections[0].footer.paragraphs[0].text = DISCLAIMER
    return doc


def docx_table(doc, rows):
    t = doc.add_table(rows=0, cols=len(rows[0]))
    t.style = "Light Grid Accent 1"
    for i, row in enumerate(rows):
        cells = t.add_row().cells
        for j, value in enumerate(row):
            cells[j].text = str(value)
            if i == 0:
                for p in cells[j].paragraphs:
                    for r in p.runs:
                        r.bold = True
    doc.add_paragraph()
    return t


def bullets(doc, items, numbered=False):
    for item in items:
        doc.add_paragraph(item, style="List Number" if numbered else "List Bullet")


def money(n):
    return f"${n:,.0f}"


# ═══ 1. Auto policy (DOCX) ═══════════════════════════════════════════════════

def auto_policy():
    doc = new_docx("Personal Auto Policy \u2014 Declarations and Policy Terms",
                   f"{INSURER} \u00b7 {INSURER_ADDR} \u00b7 Customer service {SERVICE_PHONE} \u00b7 {WEB}")

    doc.add_heading("Declarations", level=1)
    docx_table(doc, [
        ["Item", "Details"],
        ["Policy number", AUTO_POLICY],
        ["Policy period", "January 15, 2026 to January 15, 2027 (12:01 a.m. standard time at the garaging address)"],
        ["Named insureds", INSUREDS],
        ["Mailing and garaging address", HOME_ADDR],
        ["Agent", AGENT],
        ["Payment plan", "Monthly electronic funds transfer (installment fee $3 per payment)"],
    ])

    doc.add_heading("Listed vehicles", level=2)
    docx_table(doc, [
        ["Vehicle", "Year / make / model", "VIN (last 4)", "Primary use", "Annual mileage"],
        ["Vehicle 1", "2021 Honda CR-V EX", "4471", "Commute (12 miles one way)", "12,500"],
        ["Vehicle 2", "2019 Toyota Camry SE", "9032", "Pleasure", "7,000"],
    ])

    doc.add_heading("Listed drivers", level=2)
    docx_table(doc, [
        ["Driver", "Relationship", "Licensed since", "Notes"],
        ["Jordan Rivera", "Named insured", "2004", "Principal driver, Vehicle 1"],
        ["Sam Rivera", "Named insured", "2007", "Principal driver, Vehicle 2"],
        ["Maya Rivera", "Daughter (age 17)", "2026", "Occasional driver; Good Student discount applied"],
    ])

    coverages = [
        ("Bodily Injury Liability", "$100,000 each person / $300,000 each accident", "\u2014", 612),
        ("Property Damage Liability", "$100,000 each accident", "\u2014", 348),
        ("Uninsured / Underinsured Motorist Bodily Injury", "$100,000 each person / $300,000 each accident", "\u2014", 142),
        ("Medical Payments", "$5,000 each person", "\u2014", 64),
        ("Collision \u2014 Vehicle 1", "Actual cash value", "$500", 588),
        ("Collision \u2014 Vehicle 2", "Actual cash value", "$500", 472),
        ("Comprehensive \u2014 Vehicle 1", "Actual cash value", "$250", 214),
        ("Comprehensive \u2014 Vehicle 2", "Actual cash value", "$250", 176),
        ("Rental Reimbursement", "$40 per day, up to $1,200 per loss", "\u2014", 48),
        ("Roadside Assistance", "Towing up to 15 miles, jump-start, lockout, flat tire", "\u2014", 22),
    ]
    total = sum(c[3] for c in coverages)
    doc.add_heading("Coverages, limits, deductibles and annual premium", level=2)
    docx_table(doc, [["Coverage", "Limit", "Deductible", "Annual premium"]]
               + [[c[0], c[1], c[2], money(c[3])] for c in coverages]
               + [["Total annual premium", "", "", money(total)]])
    doc.add_paragraph(
        f"The total annual premium for this policy period is {money(total)}. Premiums shown already include a "
        "12% multi-policy discount (this auto policy combined with homeowners policy " + HOME_POLICY + "), "
        "a 10% Good Student discount for Maya Rivera, and a 5% anti-theft device discount on Vehicle 1. "
        "To keep the Good Student discount, proof of a B average or better must be provided by January 15, 2027.")

    doc.add_heading("Part A \u2014 Liability coverage", level=1)
    doc.add_paragraph(
        "We will pay damages for bodily injury or property damage for which any insured becomes legally responsible "
        "because of an auto accident, up to the limits shown in the Declarations. We will also defend any suit asking "
        "for these damages and pay defense costs in addition to the limit of liability.")

    doc.add_heading("Part B \u2014 Medical payments", level=1)
    doc.add_paragraph(
        "We will pay reasonable medical and funeral expenses incurred within three years of an accident by an insured "
        "or passenger, up to $5,000 per person, regardless of who caused the accident.")

    doc.add_heading("Part C \u2014 Uninsured and underinsured motorist coverage", level=1)
    doc.add_paragraph(
        "We will pay damages an insured is legally entitled to recover from the owner or operator of an uninsured or "
        "underinsured motor vehicle because of bodily injury, up to $100,000 per person and $300,000 per accident. "
        "Hit-and-run accidents must be reported to the police within 24 hours to qualify.")

    doc.add_heading("Part D \u2014 Coverage for damage to your auto", level=1)
    doc.add_paragraph(
        "Collision covers damage to a listed vehicle caused by impact with another vehicle or object, or by "
        "overturning. Comprehensive (other than collision) covers theft, fire, vandalism, falling objects, hail, "
        "flood, contact with animals (for example, hitting a deer) and glass breakage. Losses are paid at actual cash "
        "value minus the applicable deductible. On this policy, the collision deductible is $500 on both Vehicle 1 "
        "(2021 Honda CR-V) and Vehicle 2 (2019 Toyota Camry), and the comprehensive deductible is $250 on both. "
        "Liability limits are $100,000 per person and $300,000 per accident for bodily injury, and $100,000 for "
        "property damage.")
    bullets(doc, [
        "Windshield and glass repair (chip repair) is covered with no deductible. Full windshield replacement is "
        "subject to the comprehensive deductible.",
        "Custom equipment (aftermarket audio, wheels, racks) is covered up to $1,500 per vehicle unless scheduled.",
        "Rental Reimbursement pays up to $40 per day, to a maximum of $1,200 per loss, while a listed vehicle cannot "
        "be driven because of a covered collision or comprehensive loss.",
    ])

    doc.add_heading("Exclusions", level=1)
    doc.add_paragraph("This policy does not provide coverage for:")
    bullets(doc, [
        "Using a vehicle to carry people or deliver goods for a fee, including ridesharing and app-based delivery, "
        "unless the Rideshare Endorsement is added (it is not included on this policy).",
        "Racing, speed contests or use on a track.",
        "Intentional damage caused by an insured.",
        "Wear and tear, freezing, mechanical or electrical breakdown, and road damage to tires.",
        "Vehicles owned by or regularly available to an insured that are not listed in the Declarations, except a "
        "newly acquired vehicle reported within 14 days.",
    ])

    doc.add_heading("Duties after an accident or loss", level=1)
    bullets(doc, [
        f"Report the accident or loss promptly: call {CLAIMS_PHONE} (24/7) or use the {PORTAL} app.",
        "Notify the police within 24 hours of a theft or hit-and-run.",
        "Take reasonable steps to protect the vehicle from further damage; we will pay reasonable expenses for doing so.",
        "Cooperate with our investigation and allow us to inspect the vehicle before repairs.",
    ])

    doc.add_heading("Changes, cancellation and renewal", level=1)
    doc.add_paragraph(
        "You may add or remove vehicles and drivers at any time; changes are effective on the date shown on the "
        "change confirmation. We may cancel for nonpayment with 10 days' written notice, or for other permitted "
        "reasons with 30 days' notice. Renewal offers are mailed at least 30 days before the policy expires.")
    path = os.path.join(OUT, "Auto_Policy_Declarations_and_Terms.docx")
    doc.save(path)
    return path, total


# ═══ 2. Auto policy change notice (TXT) — updates figures from the policy ═════

def auto_change_notice(original_total):
    new_vehicle_premium = 1014   # collision + comprehensive + share of liability for Vehicle 3
    vehicle1_collision_saving = 156
    new_total = original_total + new_vehicle_premium - vehicle1_collision_saving
    text = f"""{INSURER_SHORT.upper()} \u2014 POLICY CHANGE CONFIRMATION (ENDORSEMENT #2)

{DISCLAIMER}

Date issued: August 12, 2026
Policy number: {AUTO_POLICY}
Named insureds: {INSUREDS}
Address: {HOME_ADDR}
Change effective: September 1, 2026 at 12:01 a.m.

Dear Jordan and Sam,

This letter confirms the changes you requested to your Personal Auto Policy. These changes replace
the corresponding entries in your original Declarations from January 15, 2026. All other terms,
limits and deductibles remain the same.

1. COLLISION DEDUCTIBLE CHANGED (Vehicle 1 only)
   Vehicle 1, 2021 Honda CR-V EX (VIN ending 4471):
   Collision deductible changed from $500 to $1,000 at your request.
   Vehicle 2, 2019 Toyota Camry SE, keeps its $500 collision deductible.
   Annual premium reduction for this change: ${vehicle1_collision_saving}.

2. VEHICLE ADDED
   Vehicle 3: 2024 Hyundai Kona SEL (VIN ending 6158), principal driver Maya Rivera.
   Coverages: same liability, uninsured motorist and medical payments limits as your other vehicles;
   Collision with a $500 deductible; Comprehensive with a $250 deductible;
   Rental Reimbursement ($40 per day, up to $1,200 per loss) and Roadside Assistance included.
   Additional annual premium for Vehicle 3: ${new_vehicle_premium:,}.

3. RIDESHARE ENDORSEMENT \u2014 NOT ADDED
   You asked whether Maya can use Vehicle 3 for app-based food delivery. Delivery for a fee is
   excluded unless the Rideshare Endorsement is added. It was not added with this change. Ask your
   agent for a quote if this use is planned; coverage begins only after the endorsement is issued.

PREMIUM SUMMARY
   Previous total annual premium:        ${original_total:,}
   Change in annual premium:              +${new_vehicle_premium - vehicle1_collision_saving:,}
   New total annual premium:             ${new_total:,}
   The prorated amount for the rest of the policy period (September 1, 2026 to January 15, 2027)
   is added to your remaining monthly payments.

REMINDER: To keep the Good Student discount for Maya Rivera, send proof of a B average or better
by January 15, 2027.

Questions? Call customer service at {SERVICE_PHONE}, contact your agent, {AGENT},
or visit {WEB}. To report a claim at any time, call {CLAIMS_PHONE}.

{INSURER}
{INSURER_ADDR}
"""
    path = os.path.join(OUT, "Auto_Policy_Change_Notice_Sep2026.txt")
    with open(path, "w", encoding="utf-8") as f:
        f.write(text)
    return path


# ═══ 3. Homeowners policy (PDF) ══════════════════════════════════════════════

def home_policy():
    pdf = PdfDoc(f"{INSURER} \u00b7 Homeowners Policy {HOME_POLICY}")
    pdf.doc_title("Homeowners Policy (HO-3 Special Form) \u2014 Declarations and Coverage Summary",
              f"Policy {HOME_POLICY} \u00b7 Policy period April 1, 2026 to April 1, 2027 \u00b7 Named insureds: {INSUREDS}")

    pdf.h2("Insured location")
    pdf.table([
        ["Item", "Details"],
        ["Residence premises", HOME_ADDR],
        ["Construction", "Wood frame, built 1998, 2,150 sq ft, two stories"],
        ["Roof", "Asphalt shingle, replaced in 2019"],
        ["Protective devices", "Central station fire and burglar alarm; deadbolts"],
        ["Mortgagee", "Casco Bay Savings Bank (fictional), loan ending 0381"],
    ], widths=(45, 135))

    pdf.h2("Section I and II coverages")
    pdf.table([
        ["Coverage", "Limit of liability", "Notes"],
        ["A \u2014 Dwelling", "$485,000", "Replacement cost"],
        ["B \u2014 Other Structures", "$48,500", "10% of Coverage A (detached garage, fence, shed)"],
        ["C \u2014 Personal Property", "$242,500", "50% of Coverage A; replacement cost"],
        ["D \u2014 Loss of Use", "$97,000", "20% of Coverage A; additional living expense"],
        ["E \u2014 Personal Liability", "$300,000", "Each occurrence"],
        ["F \u2014 Medical Payments to Others", "$5,000", "Each person"],
    ], widths=(55, 40, 85))

    pdf.h2("Deductibles")
    pdf.table([
        ["Deductible", "Amount", "Applies to"],
        ["All other perils", "$1,000", "Each loss, including theft and water damage"],
        ["Wind and hail", "2% of Coverage A = $9,700", "Each loss caused by windstorm or hail"],
        ["Scheduled personal property", "$0", "Items listed on the Scheduled Personal Property endorsement"],
    ], widths=(50, 55, 75))
    pdf.para("Example: if a windstorm causes $14,000 of roof damage, the wind and hail deductible of $9,700 applies and "
             "we pay $4,300. If a burst pipe causes $6,500 of covered water damage, the $1,000 deductible applies and "
             "we pay $5,500.")

    pdf.h2("Endorsements")
    pdf.table([
        ["Endorsement", "Limit", "Deductible"],
        ["Water Backup and Sump Discharge", "$10,000 per loss", "$1,000"],
        ["Scheduled Personal Property \u2014 engagement ring", "$8,200", "$0"],
        ["Scheduled Personal Property \u2014 wristwatch", "$4,300", "$0"],
        ["Identity Fraud Expense", "$25,000", "$0"],
    ], widths=(95, 45, 40))
    pdf.para("Without the Water Backup endorsement, damage from water that backs up through sewers or drains, or "
             "overflows from a sump pump, would not be covered.")

    pdf.h2("Special limits on Coverage C (personal property)")
    pdf.bullets([
        "Money, bank notes and coins: $200.",
        "Theft of jewelry, watches and furs: $1,500 in total, unless the item is scheduled.",
        "Theft of firearms: $2,500. Theft of silverware and goldware: $2,500.",
        "Business property on the residence premises: $2,500; away from the premises: $500.",
        "Watercraft, including trailers and outboard motors: $1,500.",
    ])

    pdf.h2("Additional coverages (in addition to the limits above)")
    pdf.bullets([
        "Debris removal: up to an additional 5% of the applicable limit.",
        "Trees, shrubs and plants: up to 5% of Coverage A, with a maximum of $500 for any one tree.",
        "Ordinance or law: up to 10% of Coverage A for costs of meeting current building codes.",
        "Fire department service charge: up to $1,000. Credit card and forgery: up to $1,000.",
        "Mold, fungus or wet rot resulting from a covered water loss: up to $5,000 per policy period.",
    ])

    pdf.h2("What is not covered")
    pdf.bullets([
        "Flood, surface water, waves and tidal water. Flood insurance must be purchased separately, for example "
        "through the National Flood Insurance Program. This household does not currently have a flood policy.",
        "Earth movement, including earthquake, landslide and sinkhole collapse.",
        "Wear and tear, deterioration, rust, rot, and damage from insects, birds or rodents.",
        "Continuous or repeated leakage of water over 14 days or more.",
        "Neglect, intentional loss, and power failure that starts away from the residence premises.",
    ])

    pdf.h2("Loss settlement")
    pdf.para("Dwelling losses are paid at replacement cost when Coverage A is at least 80% of the full replacement cost "
             "of the home. Personal property is paid at actual cash value first; the remaining recoverable depreciation "
             "is paid when the item is repaired or replaced within 180 days of the loss.")

    pdf.h2("Your duties after a loss")
    pdf.bullets([
        f"Notify us promptly at {CLAIMS_PHONE} (24/7) or in the {PORTAL} app, and the police in case of theft.",
        "Protect the property from further damage and make reasonable temporary repairs. Keep all receipts.",
        "Prepare an inventory of damaged personal property with quantities, cost and date of purchase.",
        "Send a signed, sworn proof of loss within 60 days of our request.",
    ])

    pdf.h2("Premium")
    pdf.para("Total annual premium: $1,684. Discounts included: multi-policy 12% (with auto policy "
             f"{AUTO_POLICY}), protective devices 5%, and claims-free 7% (no claims in the last five years).")
    return pdf.save("Homeowners_Policy_HO3_2026.pdf")


# ═══ 4. Health plans summary of benefits (PDF) ═══════════════════════════════

def health_summary():
    pdf = PdfDoc(f"{EMPLOYER} \u00b7 2027 Medical Plans \u00b7 administered by Harbor Point Health")
    pdf.doc_title("2027 Summary of Benefits \u2014 Employee Medical Plans",
              f"For employees of {EMPLOYER} and their dependents \u00b7 Plan year January 1 to December 31, 2027")
    pdf.para("You can choose one of three medical plans. All plans cover in-network preventive care at no cost. "
             "Amounts are what you pay; \u201cded.\u201d means the cost applies after the deductible is met.")

    pdf.h2("Deductibles and out-of-pocket maximums (individual / family)")
    pdf.table([
        ["", "Gold PPO", "Silver HMO", "Bronze HDHP"],
        ["In-network deductible", "$500 / $1,000", "$1,500 / $3,000", "$3,200 / $6,400"],
        ["Out-of-network deductible", "$1,500 / $3,000", "Not covered", "$6,000 / $12,000"],
        ["In-network out-of-pocket max", "$3,000 / $6,000", "$5,500 / $11,000", "$6,500 / $13,000"],
        ["Coinsurance after deductible", "10% in / 40% out", "20% in-network", "20% in / 50% out"],
        ["HSA eligible", "No", "No", "Yes"],
    ], widths=(54, 42, 42, 42))
    pdf.para("In short: the Gold PPO deductible is $500 for an individual and $1,000 for a family; the Silver HMO "
             "deductible is $1,500 / $3,000; the Bronze HDHP deductible is $3,200 / $6,400. The Silver HMO has no "
             "out-of-network coverage except for emergencies. The plan names in full are HarborCare Gold PPO, "
             "HarborCare Silver HMO and HarborCare Bronze HDHP.")

    pdf.h2("Common services")
    pdf.table([
        ["Service", "Gold PPO", "Silver HMO", "Bronze HDHP"],
        ["Preventive care", "$0", "$0", "$0"],
        ["Primary care visit", "$25 copay", "$35 copay", "20% after ded."],
        ["Specialist visit (HMO: referral)", "$50 copay", "$70 copay", "20% after ded."],
        ["HarborCare Virtual (telehealth)", "$0", "$10 copay", "20% after ded."],
        ["Mental health office visit", "$25 copay", "$35 copay", "20% after ded."],
        ["Urgent care", "$50 copay", "$75 copay", "20% after ded."],
        ["Emergency room*", "$250 copay", "$350 copay", "20% after ded."],
        ["Inpatient hospital stay", "10% after ded.", "20% after ded.", "20% after ded."],
        ["MRI / CT scan**", "10% after ded.", "20% after ded.", "20% after ded."],
        ["Physical therapy (30 visits/yr)", "$40 copay", "$50 copay", "20% after ded."],
        ["Chiropractic (12 visits/yr)", "$40 copay", "$50 copay", "Not covered"],
    ], widths=(60, 40, 40, 40))
    pdf.para("* The emergency room copay is waived if you are admitted to the hospital. ** MRI and CT scans need prior "
             "authorization. On the Silver HMO, specialist visits require a referral from your primary care provider.")

    pdf.h2("Prescription drugs (30-day retail supply)")
    pdf.table([
        ["Tier", "Gold PPO", "Silver HMO", "Bronze HDHP"],
        ["Tier 1: generic", "$10", "$15", "$10 after ded."],
        ["Tier 2: preferred brand", "$40", "$50", "20% after ded."],
        ["Tier 3: non-preferred brand", "$75", "$90", "20% after ded."],
        ["Specialty drugs", "20% up to $250", "20% up to $300", "20% after ded."],
    ], widths=(60, 40, 40, 40))
    pdf.para("Specialty drugs are filled through Harbor Point Specialty Rx.")
    pdf.para("A 90-day supply through mail order costs two times the 30-day copay. On the Bronze HDHP, generic "
             "preventive medications on the Preventive Drug List (for example, blood pressure and cholesterol "
             "medicines) are covered at $0 before the deductible.")

    pdf.h2("How the plans differ")
    pdf.bullets([
        "Gold PPO: nationwide network, no referrals needed, and out-of-network coverage. Highest paycheck cost, "
        "lowest cost when you use care.",
        "Silver HMO: New England HMO network. You must choose a primary care provider (PCP), and specialists "
        "require a referral from your PCP. No out-of-network coverage except emergencies.",
        "Bronze HDHP: lowest paycheck cost. You pay the full negotiated price for most care until the deductible "
        "is met. Eligible for a Health Savings Account (HSA) with an employer contribution.",
    ])

    pdf.h2("Prior authorization")
    pdf.para("Prior authorization is required for planned inpatient stays, MRI and CT scans, outpatient surgery, "
             "and specialty drugs. Your in-network provider requests it. Without required authorization, benefits "
             "may be reduced by 50%.")
    pdf.para(f"Questions about benefits or claims: Harbor Point Health member services, {SERVICE_PHONE}, "
             "Monday to Friday, 8 a.m. to 8 p.m. Eastern.")
    return pdf.save("Health_Plans_Summary_of_Benefits_2027.pdf")


# ═══ 5. Benefits enrollment guide (PDF) ══════════════════════════════════════

def enrollment_guide():
    pdf = PdfDoc(f"{EMPLOYER} \u00b7 2027 Benefits Enrollment Guide")
    pdf.doc_title("2027 Benefits Enrollment Guide",
              f"{EMPLOYER} \u00b7 Open enrollment November 2 to November 20, 2026 \u00b7 Coverage effective January 1, 2027")

    pdf.h2("Key dates")
    pdf.table([
        ["Date", "What happens"],
        ["November 2, 2026", "Open enrollment begins on the Lakeshore Benefits Hub"],
        ["November 12, 2026", "Benefits fair (virtual), 12:00 to 2:00 p.m. Eastern"],
        ["November 20, 2026, 5:00 p.m. Eastern", "Open enrollment ends; elections are final"],
        ["January 1, 2027", "New elections and contributions take effect"],
        ["January 31, 2027", "Deadline to complete the wellness activities for the 2027 incentive"],
    ], widths=(60, 120))
    pdf.para("If you do not make new elections, your current medical, dental and vision coverage continues for 2027 at "
             "the new contribution rates, but flexible spending account elections do not carry over: you must "
             "re-enroll in an FSA every year.")

    pdf.h2("Who is eligible")
    pdf.bullets([
        "Employees regularly scheduled to work 30 or more hours per week.",
        "New hires: coverage starts on the first day of the month after 30 days of employment.",
        "Dependents: your spouse or registered domestic partner, and children up to age 26.",
    ])

    pdf.h2("Your biweekly medical contributions (26 pay periods)")
    pdf.table([
        ["Plan", "Employee", "+ Spouse", "+ Children", "Family"],
        ["Gold PPO", "$86.50", "$201.40", "$172.80", "$298.60"],
        ["Silver HMO", "$48.20", "$121.70", "$103.90", "$187.30"],
        ["Bronze HDHP", "$14.75", "$52.40", "$44.10", "$91.60"],
    ], widths=(44, 34, 34, 34, 34), align=("LEFT", "RIGHT", "RIGHT", "RIGHT", "RIGHT"))
    pdf.para("For example, family coverage on the Gold PPO costs $298.60 per paycheck ($7,763.60 per year), and "
             "employee-only coverage on the Bronze HDHP costs $14.75 per paycheck ($383.50 per year). See the 2027 "
             "Summary of Benefits for deductibles, copays and coverage details of each plan.")

    pdf.h2("Health Savings Account (Bronze HDHP only)")
    pdf.para("Lakeshore Analytics contributes $750 per year for employee-only coverage or $1,500 per year for any other "
             "coverage level, deposited in equal amounts each pay period. You can add your own pre-tax contributions "
             "up to the annual IRS limit and change them at any time. The HSA is yours to keep if you leave the company. "
             "You cannot have an HSA and a general healthcare FSA at the same time; a limited-purpose FSA for dental "
             "and vision expenses is available instead.")

    pdf.h2("Wellness incentive")
    pdf.para("Complete an annual physical and the online health assessment by January 31, 2027 to earn $300. Bronze HDHP "
             "members receive it as an HSA deposit; Gold and Silver members receive it as a premium credit spread over "
             "the remaining paychecks of 2027.")

    pdf.h2("Dental and vision")
    pdf.table([
        ["Benefit", "Harbor Point Dental", "Harbor Point Vision"],
        ["Biweekly cost, employee only / family", "$5.10 / $17.40", "$1.85 / $6.20"],
        ["Preventive care", "100% (two cleanings per year)", "Eye exam: $10 copay, once every 12 months"],
        ["Basic services (fillings, extractions)", "80% after $50 deductible", "\u2014"],
        ["Major services (crowns, bridges)", "50% after $50 deductible", "\u2014"],
        ["Annual maximum", "$1,500 per person", "Frames: $150 allowance every 12 months"],
        ["Orthodontia", "50%, children under 19, $1,500 lifetime", "Contact lenses: $150 allowance"],
    ], widths=(62, 60, 58))

    pdf.h2("Life and disability insurance")
    pdf.bullets([
        "Basic life and AD&D: 1x annual salary up to $150,000, paid by Lakeshore Analytics.",
        "Supplemental life: 1x to 5x salary, up to $750,000. Amounts above $300,000 need evidence of insurability.",
        "Spouse life: $10,000 increments up to $150,000 (not more than 50% of the employee's supplemental amount).",
        "Short-term disability: 60% of weekly pay up to $1,500 per week, after a 7-day waiting period, for up to 12 weeks.",
        "Long-term disability: 60% of monthly pay up to $10,000 per month, starting after 90 days.",
    ])

    pdf.h2("Changing benefits during the year")
    pdf.para("Outside open enrollment, you can change elections only after a qualifying life event, such as marriage, "
             "divorce, the birth or adoption of a child, or losing other coverage. Report the event on the Lakeshore "
             "Benefits Hub within 30 days (60 days for birth or adoption) and upload supporting documents.")
    pdf.para("Benefits questions: HR Benefits Team, benefits@lakeshore-analytics.example, extension 4120. Medical plan "
             f"questions: Harbor Point Health member services, {SERVICE_PHONE}.")
    return pdf.save("Lakeshore_Benefits_Enrollment_Guide_2027.pdf")


# ═══ 6. Claims handbook (DOCX) ═══════════════════════════════════════════════

def claims_handbook():
    doc = new_docx(f"{INSURER_SHORT} Policyholder Claims Handbook",
                   f"How to report and follow up on auto, home and health claims \u00b7 Claims line {CLAIMS_PHONE} (24/7)")

    doc.add_heading("Before you file", level=1)
    bullets(doc, [
        "Make sure everyone is safe. Call 911 if anyone is injured or there is a fire, gas leak or crime in progress.",
        "Prevent further damage if it is safe to do so (cover a broken window, shut off the water main).",
        "Take photos or video of the damage and the scene before cleaning up or making repairs.",
    ])

    doc.add_heading("Three ways to report a claim", level=1)
    bullets(doc, [
        f"Phone: {CLAIMS_PHONE}, 24 hours a day, 7 days a week.",
        f"App: the {PORTAL} app (iOS and Android) \u2014 upload photos and track status.",
        f"Online: {WEB}/claims.",
    ])
    doc.add_paragraph("Have your policy number ready. You will receive a claim number by text and email within minutes.")

    doc.add_heading("Auto claims step by step", level=1)
    bullets(doc, [
        "Report the claim as soon as possible. A police report is required for theft, hit-and-run accidents and "
        "accidents with injuries; report thefts and hit-and-runs to the police within 24 hours.",
        "An adjuster contacts you within 1 business day.",
        "Vehicle inspection within 3 business days, by photo estimate in the app or at a ShieldCare Network shop.",
        "Repairs: you may choose any shop. Repairs at a ShieldCare Network shop come with a lifetime guarantee for as "
        "long as you own the vehicle, and we pay the shop directly.",
        "Rental car: if your policy has Rental Reimbursement, we pay up to the daily and per-loss limits in your "
        "Declarations while your car is being repaired.",
        "Total loss: we pay the actual cash value minus your deductible, within 10 business days after we receive the "
        "signed title and lien release.",
    ], numbered=True)

    doc.add_heading("Home claims step by step", level=1)
    bullets(doc, [
        "Make temporary repairs to prevent further damage. Temporary repairs up to $2,500 do not need our prior "
        "approval; keep all receipts.",
        "An adjuster contacts you within 2 business days. For losses over $25,000, an adjuster visits in person.",
        "If your home is unlivable, Coverage D (Loss of Use) pays reasonable additional living expenses such as "
        "a hotel and meals above your normal costs. Keep receipts.",
        "List damaged personal property with quantity, description, age and estimated cost.",
        "We pay the actual cash value first. Recoverable depreciation is paid when you repair or replace items "
        "within 180 days and send the receipts.",
    ], numbered=True)

    doc.add_heading("Health claims", level=1)
    doc.add_paragraph(
        "In-network providers file claims for you. If you see an out-of-network provider, submit an itemized bill and "
        "claim form within 365 days of the date of service. After each claim you receive an Explanation of Benefits "
        "(EOB) showing what the plan paid and what you owe. An EOB is not a bill.")
    doc.add_heading("Appealing a health claim decision", level=2)
    docx_table(doc, [
        ["Step", "Deadline for you", "Our decision"],
        ["First-level internal appeal", "Within 180 days of the denial", "30 days (pre-service) or 60 days (post-service)"],
        ["Urgent care appeal", "As soon as possible", "Within 72 hours"],
        ["External review by an independent reviewer", "Within 4 months of the final internal denial", "Within 45 days"],
    ])

    doc.add_heading("Documents checklist", level=1)
    docx_table(doc, [
        ["Claim type", "What to have ready"],
        ["Auto accident", "Photos, other driver's name, insurance and plate, police report number, witness contacts"],
        ["Auto theft", "Police report number, all keys and fobs, title or loan information"],
        ["Home damage", "Photos/video, temporary repair receipts, contractor estimates, inventory of damaged items"],
        ["Out-of-network health", "Itemized bill (diagnosis and procedure codes), claim form, proof of payment"],
    ])

    doc.add_heading("Payment and claim status", level=1)
    doc.add_paragraph(
        f"Track your claim in the {PORTAL} app. After you agree to a settlement, payment is sent by direct deposit "
        "within 5 business days (paper checks take up to 10 business days). Our goal is to settle most auto and home "
        "claims within 30 days of the first report. If a mortgage lender is listed on your homeowners policy, "
        "payments for dwelling damage are made out to you and the lender jointly.")

    doc.add_heading("Reporting suspected fraud", level=1)
    doc.add_paragraph(f"Call the confidential fraud line at {FRAUD_PHONE}. You can report anonymously.")
    path = os.path.join(OUT, "Claims_Handbook.docx")
    doc.save(path)
    return path


# ═══ 7. FAQ (TXT) ════════════════════════════════════════════════════════════

def faq():
    qa = [
        ("Does my homeowners policy cover flooding from heavy rain?",
         "No. Flood and surface water are excluded from the HO-3 homeowners policy. Flood coverage must be bought "
         "separately, for example through the National Flood Insurance Program. Water that backs up through a drain "
         "or sump pump is different: it is covered up to $10,000 if you have the Water Backup endorsement."),
        ("What happens if a storm damages my roof?",
         "Wind and hail losses have their own deductible of 2% of Coverage A. On a $485,000 dwelling limit that is "
         "$9,700, so smaller roof repairs may cost less than the deductible."),
        ("Is my engagement ring covered if it is stolen?",
         "Theft of jewelry is limited to $1,500 in total unless the item is scheduled. A scheduled ring is covered for "
         "its listed value with no deductible."),
        ("Do I have to use a ShieldCare Network body shop?",
         "No. You can choose any repair shop. Network shops add a lifetime repair guarantee and bill us directly."),
        ("How quickly will an adjuster contact me?",
         "Auto claims: within 1 business day. Home claims: within 2 business days."),
        ("Is hitting a deer a collision or a comprehensive claim?",
         "Contact with an animal is covered under Comprehensive, so the comprehensive deductible applies, not the "
         "collision deductible."),
        ("Can my teenager drive for a food delivery app?",
         "Delivering goods for a fee is excluded under the auto policy unless the Rideshare Endorsement is added. "
         "Coverage for that use only starts once the endorsement is issued."),
        ("How do I add a car to my auto policy?",
         "Call your agent or customer service, or use the app. A newly acquired vehicle has automatic coverage for "
         "14 days, but it must be reported within that time."),
        ("How long do I have to submit an out-of-network medical claim?",
         "Within 365 days of the date of service. In-network providers submit claims for you."),
        ("My health claim was denied. What can I do?",
         "File a first-level internal appeal within 180 days of the denial. If it is denied again, you can request an "
         "external review within 4 months of the final internal denial. Urgent appeals are decided within 72 hours."),
        ("Which medical plan lets me open an HSA?",
         "Only the HarborCare Bronze HDHP is HSA-eligible. Lakeshore Analytics contributes $750 a year for employee-"
         "only coverage or $1,500 for other coverage levels."),
        ("Do I need a referral to see a specialist?",
         "On the Silver HMO, yes: specialists require a referral from your primary care provider. The Gold PPO and "
         "Bronze HDHP do not require referrals."),
        ("Is telehealth covered?",
         "Yes. HarborCare Virtual visits cost $0 on Gold, a $10 copay on Silver, and 20% after the deductible on Bronze."),
        ("Can I change my medical plan in the middle of the year?",
         "Only after a qualifying life event such as marriage, birth or adoption, or losing other coverage. Report it "
         "within 30 days (60 days for birth or adoption)."),
        ("Do my FSA elections carry over to next year?",
         "No. Flexible spending account elections must be made again every open enrollment."),
        ("How is a damaged TV paid under my homeowners policy?",
         "We pay the actual cash value first, then the remaining recoverable depreciation when you replace it within "
         "180 days and send the receipt."),
        ("When are claim payments made?",
         "Within 5 business days of agreeing to a settlement by direct deposit, or up to 10 business days by check."),
        ("Who do I call to report suspected insurance fraud?",
         f"The confidential fraud line, {FRAUD_PHONE}. Reports can be anonymous."),
    ]
    lines = [f"{INSURER_SHORT.upper()} \u2014 FREQUENTLY ASKED QUESTIONS", "", DISCLAIMER, "",
             f"Claims (24/7): {CLAIMS_PHONE}   Customer service: {SERVICE_PHONE}   Web: {WEB}", ""]
    for i, (q, a) in enumerate(qa, 1):
        lines += [f"Q{i}. {q}", f"A: {a}", ""]
    path = os.path.join(OUT, "Policyholder_FAQ.txt")
    with open(path, "w", encoding="utf-8") as f:
        f.write("\n".join(lines))
    return path


def main():
    files = []
    auto_path, auto_total = auto_policy()
    files.append(auto_path)
    files.append(auto_change_notice(auto_total))
    files.append(home_policy())
    files.append(health_summary())
    files.append(enrollment_guide())
    files.append(claims_handbook())
    files.append(faq())
    for f in files:
        print(f"{os.path.getsize(f):>8,} bytes  {os.path.basename(f)}")
    return 0


if __name__ == "__main__":
    sys.exit(main())
