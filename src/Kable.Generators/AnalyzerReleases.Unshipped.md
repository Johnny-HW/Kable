; Unshipped analyzer release
### New Rules

Rule ID | Category | Severity | Notes
--------|----------|----------|-------
KABLEPACK001 | Kable.ProtocolPack | Error | Protocol pack YAML parse failure
KABLEPACK002 | Kable.ProtocolPack | Error | Protocol pack validation failure
KABLEPACK003 | Kable.ProtocolPack | Info | Missing csharp.namespace
KABLEPACK004 | Kable.ProtocolPack | Warning | Orphan protocol pack YAML
KABLEPACK005 | Kable.ProtocolPack | Error | Unexpected protocol pack generator failure
KABLEGEN001 | Kable.Generators | Error | DeviceCommand type and containing types must be partial
KABLES7001 | Kable.Generators.S7 | Error | S7DataBlock type and containing types must be partial
KABLES7002 | Kable.Generators.S7 | Error | S7DataBlock field offset or length is invalid or overlaps another field
KABLES7003 | Kable.Generators.S7 | Error | S7Field member type is not supported by S7DataBlock generator
KABLELOC001 | Kable.Generators.Localization | Error | Translation YAML could not be parsed
KABLELOC002 | Kable.Generators.Localization | Error | Invalid translation YAML entry
KABLEGEM001 | Kable.Generators.Gem | Error | GemHandler containing type must be partial
KABLEGEM002 | Kable.Generators.Gem | Error | Unsupported GemHandler method signature or attribute arguments
KABLEGEM003 | Kable.Generators.Gem | Error | Duplicate GemHandler (Stream, Function) on the same type
KABLEGEM004 | Kable.Generators.Gem | Error | Invalid GemHandler GuardProperty
