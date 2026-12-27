## Release 0.2.0

### New Rules

Rule ID | Category | Severity | Notes
--------|----------|----------|-------
GOB005 | GobDotNet | Warning | GobStructGenerator: [GobStruct] type can be encoded, not decoded into
GOB006 | GobDotNet | Error | GobStructGenerator: two properties with one wire name (a new property hiding an inherited one)

## Release 0.1.0

### New Rules

Rule ID | Category | Severity | Notes
--------|----------|----------|-------
GOB001 | GobDotNet | Warning | GobStructGenerator: [GobStruct] class is not partial; reflection fallback
GOB002 | GobDotNet | Error | GobStructGenerator: mixed [GobField(Order = N)] usage
GOB003 | GobDotNet | Error | GobStructGenerator: unsupported property type
GOB004 | GobDotNet | Error | GobStructGenerator: [GobStruct] on an abstract type
