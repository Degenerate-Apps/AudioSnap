# Third-party notices

AudioSnap is built on Avalonia, the Inter typeface, SkiaSharp, HarfBuzzSharp,
MicroCom, and .NET. The Windows package includes the relevant license and notice
texts in `licenses/`. The dependency lockfiles identify the exact package versions.

- [Avalonia](https://github.com/AvaloniaUI/Avalonia), MIT.
- [Avalonia's ANGLE build](https://github.com/AvaloniaUI/angle), upstream license and notices supplied with the native package.
- [Inter](https://github.com/rsms/inter), SIL Open Font License 1.1.
- [SkiaSharp](https://github.com/mono/SkiaSharp) and [HarfBuzzSharp](https://github.com/mono/SkiaSharp), MIT wrappers and their native third-party notices.
- [MicroCom](https://github.com/kekekeks/MicroCom) and [Tmds.DBus](https://github.com/tmds/Tmds.DBus), MIT.
- [Microsoft .NET](https://github.com/dotnet/runtime), MIT and the runtime's third-party notices.

## Suite appearance typefaces

The 20 bundled appearance families are distributed under their original SIL Open
Font License 1.1. Exact original per-family notices are in
`licenses/suite-fonts/`, with license text also shipped in the Windows package.
The six system choices use Windows-installed fonts and do not redistribute them.
Theme labels and color data are drawn from the user-approved suite interchange
catalog; AudioSnap implements its own renderer and preferences code. The four
bundled suite illustrations are optional and are shown only for matching presets.
