; Shipped analyzer releases
; https://github.com/dotnet/roslyn-analyzers/blob/main/src/Microsoft.CodeAnalysis.Analyzers/ReleaseTrackingAnalyzers.Help.md

## Release 0.1.0

### New Rules

Rule ID | Category | Severity | Notes
--------|----------|----------|-------
HKWLOC0001 | HKW.Localization | Error | Invalid localization JSON
HKWLOC0002 | HKW.Localization | Error | Duplicate or reserved localization identifier
HKWLOC0003 | HKW.Localization | Error | Localization placeholder mismatch
HKWLOC0004 | HKW.Localization | Warning | Missing translation key in sibling language file
HKWLOC0005 | HKW.Localization | Warning | Orphan translation key in sibling language file
HKWLOC0006 | HKW.Localization | Warning | Primary localization file not found
HKWLOC0007 | HKW.Localization | Error | Invalid LocalizationClass declaration
HKWLOC0008 | HKW.Localization | Error | Invalid localization placeholder or template
HKWLOC0009 | HKW.Localization | Warning | Ambiguous primary localization file match
HKWLOC0010 | HKW.Localization | Warning | Sparse localization placeholder indexes
