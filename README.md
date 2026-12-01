# TiXL extensions by banidu

Source extensions for [TiXL](https://github.com/tixl3d/tixl), kept in their own repository like
[pixtur/tixl-examples-pixtur](https://github.com/pixtur/tixl-examples-pixtur) and listed through the
community registry conventions of [tixl3d/extensions](https://github.com/tixl3d/extensions).

Each folder is one TiXL project: operators in `Symbols/`, assets in `Assets/`, native libraries in
`dependencies/` with their licence texts in `dependencies/licenses/`, and an `extension.json` that
lists the published versions.

## Installing

TiXL installs source extensions from the reviewed registry in **Settings → Extensions**. To try this
collection before it is listed there, point TiXL at its registry file:

```
TIXL_EXTENSIONS_REGISTRY=https://raw.githubusercontent.com/banidu-512/tixl-extensions-banidu/main/registry.json
```

For a local checkout, the same variable accepts a file path or a `;`-separated list.

## Adding an extension

1. Copy `Template/` to `<Name>/`, rename `Template.csproj` and `Template.csproj.DotSettings`.
2. In the copied `.csproj`: a new `RootNamespace`, new GUIDs for `HomeGuid` and `PackageId`, the
   `TixlExtensionId` as `banidu.<Name>`, and a real `Title` and one-sentence `Description`.
   `PackageLicenseExpression` is the strictest licence of the code and everything shipped with it.
3. Operators go into `Symbols/` — `.cs` with a `[Guid]`, and the `.t3`/`.t3ui` files the editor writes.
   Never regenerate GUIDs: projects refer to operators and inputs by them.
4. Native libraries go into `dependencies/`, their licence texts into `dependencies/licenses/`.
   NuGet packages need a `PackageReference`; list the ones the extension must carry in
   `<TixlCopyLocalPackages>`. Never use `CopyLocalLockFileAssemblies`.
5. Add the entry to `registry.json` or bump `extension.json` (see below), then open the folder in
   TiXL and use the operators in a real project.

## Publishing a version

1. In TiXL, **Share Project** builds `<id>.<version>.nupkg` and offers to add the version to a
   registry. Raise `VersionPrefix` first.
2. Upload the nupkg to a GitHub release tagged `<Name>-v<version>`.
3. For a tracked extension (a `track` entry in `registry.json`), append the version to the folder's
   `extension.json`:

   ```json
   {
     "id": "banidu.Template",
     "versions": [
       { "version": "1.0.1", "minTixlVersion": "4.4.0.17",
         "url": "https://github.com/banidu-512/tixl-extensions-banidu/releases/download/Template-v1.0.1/banidu.Template.1.0.1.nupkg",
         "size": 12345, "sha256": "…", "published": "2026-12-01" }
     ]
   }
   ```

   Without a `track`, list `versions` directly in `registry.json`.
4. To have the extension appear for every user, propose the same entry to
   [tixl3d/extensions](https://github.com/tixl3d/extensions) with a pull request.

## Licence

Each extension declares its own licence in its `.csproj` and ships the texts of its natives in
`dependencies/licenses/`. The repository scaffolding itself is MIT (see `LICENSE`).
