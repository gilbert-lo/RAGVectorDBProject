# Demo documents

A coherent set of **fictional** documents for the public demo. Harbor Point Mutual (insurer),
Lakeshore Analytics (employer), the Rivera household, all addresses, policy numbers and amounts
are invented. Phone numbers use the reserved 555-01xx range and web addresses the `.example` domain.

| File | Format | Contents |
|------|--------|----------|
| `Auto_Policy_Declarations_and_Terms.docx` | Word | Auto policy HPM-AU-2026-04187: vehicles, drivers, coverages, deductibles, premiums, exclusions |
| `Auto_Policy_Change_Notice_Sep2026.txt` | Text | Endorsement #2 (effective Sept 1, 2026): **raises Vehicle 1's collision deductible to $1,000**, adds a third vehicle |
| `Homeowners_Policy_HO3_2026.pdf` | PDF, 3 pages | HO-3 policy HPM-HO-2026-11873: coverages A–F, deductibles (incl. 2% wind/hail), endorsements, exclusions |
| `Health_Plans_Summary_of_Benefits_2027.pdf` | PDF, 2 pages | Gold PPO / Silver HMO / Bronze HDHP: deductibles, copays, prescriptions |
| `Lakeshore_Benefits_Enrollment_Guide_2027.pdf` | PDF, 2 pages | Open enrollment dates, paycheck costs, HSA, dental/vision, life/disability |
| `Claims_Handbook.docx` | Word | How to file auto, home and health claims; timelines; appeals; checklists |
| `Policyholder_FAQ.txt` | Text | 18 questions and answers that reference the other documents |

## Regenerate or edit

```powershell
python generate_demo_docs.py
```
Requires `python-docx` and `fpdf2` (`pip install python-docx fpdf2`). All content lives in the script.

## Load them into the demo collection

```powershell
cd ../WebAPI
dotnet user-secrets set "Chroma:CollectionName" "demo-kb"
dotnet run          # then in the app: Rebuild Collection with these 7 files (the profile is generated automatically)
dotnet user-secrets remove "Chroma:CollectionName"
```

## Questions that show off the app

- **Updated information:** "What is the collision deductible on the Honda CR-V?" (the change notice raised it from $500 to $1,000)
- **Follow-ups:** "What's the wind and hail deductible on the home policy?" → "And for a burst pipe?"
- **Across documents:** "How much does family coverage on the Gold PPO cost per paycheck, and what is its deductible?"
- **Exclusions:** "Is flood damage covered?" / "Can Maya use her car for food delivery?"
- **Exact terms (keyword search):** "What is policy HPM-HO-2026-11873's personal liability limit?"
- **Comparison:** "Compare the Silver HMO and Bronze HDHP for someone who sees a specialist often."
- **Not in the documents:** "Does the policy cover pet insurance?" (should answer that it isn't in the documents)
