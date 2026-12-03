# Scene compatibility fixture

Asian Temple in the Mountains was tested using a public download linked by SkinPack. Its project manifest identifies Steam Workshop item 3750813609. The VSTHEMES link returned HTTP 502, so the ZIP could not be compared byte-for-byte with that edition. No fixture files are distributed with LiveDesk.

The package is PKGV0024 and contains 57 resources. The scene has two image objects, nine particle objects, a script-backed clock and one audio object. The scene uses fog, rain, splashes, leaves, birds and lightning presets, animated camera/parallax, sound, and color effects. The effect graph contains Gaussian blur and composite passes with temporary buffers, cloud shading, depth parallax, foliage sway and opacity. The package includes 14 shader sources. The outer archive contains 25 additional SHDV-wrapped DXBC blobs. Source includes refer to runtime headers such as common.h, common_blending.h, common_perspective.h and common_composite.h. Original rendering still requires compatible shader semantics, material bindings, render targets, particles, text and scene scripting. LiveDesk does not execute the fixture's shader blobs or scripts.

The importer can now decode the static BC1/LZ4 background from TEXB0004 and list the shader and effect requirements. It marks this scene as preview-only. For private regression testing run:

```sh
dotnet run --project tests/LibrarySmoke -c Release -- /local/path/to/fixture.zip
```

Source references: [VSTHEMES announcement](https://t.me/versusthemes/24205), [project manifest identity](https://steamcommunity.com/sharedfiles/filedetails/?id=3750813609), [SkinPack download page](https://skinpacks.com/asian-temple-in-the-mountains-live-wallpaper/).
