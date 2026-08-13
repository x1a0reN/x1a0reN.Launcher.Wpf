# Remote C# compiler references

These gzip resources are metadata references only. The Launcher validates and
atomically releases them to:

`C:\ProgramData\VeriGate\CompilerReferences\managed-20260728-v1`

`RemoteCommandExecutor` accepts only files with the pinned assembly identity,
raw byte count, and SHA-256 before staging them into its ASCII-only compiler
workspace.

Source snapshot:

`C:\Users\x1a0reN\AppData\LocalLow\____________II\Managed_Dump\OFFLINE_FULL_20260728_212046\FULL_MANAGED`

| Resource | Raw bytes | Raw SHA-256 | Gzip bytes | Gzip SHA-256 |
| --- | ---: | --- | ---: | --- |
| `UnityEngine.dll.gz` | 1,079,296 | `916757D5FE1E8D69283000FA740A47349C5C3EC3F6748FD0F84043FF9AB4CE12` | 214,528 | `31317D8D22DE9BB66B7E2F7CE708C83DBDDAE36FA8EBD4CDB3D5CAF2EEC96E44` |
| `Assembly-CSharp.dll.gz` | 5,252,096 | `B6FE97BC4783641B2DB0CF4CA7213FA146A1FE90CDAAA19339289E8D96BCEAAF` | 1,311,917 | `681EB8B850B3142AE727C9C8B8308A31774097D0E179792997B7DB03B0CA7E0B` |

Do not replace these files with the protected DLLs from the game installation
directory. Those files are not valid CLR metadata images on disk.
