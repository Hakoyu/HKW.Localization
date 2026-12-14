; Unshipped analyzer releases
; https://github.com/dotnet/roslyn-analyzers/blob/main/src/Microsoft.CodeAnalysis.Analyzers/ReleaseTrackingAnalyzers.Help.md

### New Rules

Rule ID | Category | Severity | Notes
--------|----------|----------|-------
HKWLOC001 | HKW.Localization | Error | Invalid localization JSON
HKWLOC002 | HKW.Localization | Error | Duplicate or reserved localization identifier
HKWLOC003 | HKW.Localization | Error | Localization placeholder mismatch
HKWLOC004 | HKW.Localization | Warning | Missing translation key in sibling language file
HKWLOC005 | HKW.Localization | Warning | Orphan translation key in sibling language file
HKWLOC006 | HKW.Localization | Warning | Primary localization file not found
HKWLOC007 | HKW.Localization | Error | Invalid LocalizationClass declaration
HKWLOC008 | HKW.Localization | Error | Invalid localization placeholder or template
HKWLOC009 | HKW.Localization | Warning | Ambiguous primary localization file match
HKWLOC010 | HKW.Localization | Warning | Sparse localization placeholder indexes
