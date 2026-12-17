# Packing with Paket

With Paket's targets, `dotnet pack` stops NuGet once it writes the nuspec. Paket then rewrites the dependencies and packs
again from that nuspec. That repack cannot build a symbols package (`IncludeSymbols` with `snupkg` fails with NU5005).
It also turns each `nuget X = 1.2.3` pin into an exact `[1.2.3]` dependency. A repository that publishes packages lists
`dotnet/Common.Pack.targets` in the `Build` group next to `Common.Pack.props`. NuGet's own pack then writes the package:
each framework gets a dependency group, every dependency is a floor (`1.2.3`, meaning at least 1.2.3), and packages
`Common.targets` marks private stay out. A project that ships a `.snupkg` also sets `<DebugType>portable</DebugType>`,
because `Common.props` embeds the PDB in the assembly and leaves the symbols package empty (NU5017).
Common.targets imports it when the `Build` group lists it; nothing changes for a repository that does not.
