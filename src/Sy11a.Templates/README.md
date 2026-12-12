# Sy11a.Templates

`dotnet new` item templates for the sy11a shape patterns. Their output builds clean under the Sy11a.Analyzers policy
(`-warnaserror`) on its own.

```sh
dotnet new install Sy11a.Templates@<version>   # the version your Sy11a.Analyzers pin has; sy11a-lint bump does this
```

| Short name | Emits |
|---|---|
| `sy11a-module --shape value-object -n Money` | `IValueObject.cs` and the first value object, `Money.cs` |
| `sy11a-module --shape aggregate -n Order` | `IAggregateRoot.cs`, the first aggregate `Order.cs` and its item `OrderItem.cs` |
| `sy11a-value-object -n Price` | a further value object; needs `IValueObject` in the namespace (from `sy11a-module --shape value-object`) |
| `sy11a-aggregate -n Invoice` | a further aggregate and its item; needs `IAggregateRoot` (from `sy11a-module --shape aggregate`) |
| `sy11a-command -n PlaceOrder` | the command record and a static handler |
| `sy11a-query -n GetOrder` | the query record, its result record and a static handler |

**Start each shape with `sy11a-module --shape ...`.** It creates the marker (`IValueObject` or `IAggregateRoot`)
together with the first type: run it once per shape and namespace. It emits both at once because a marker that nothing
uses yet fails MA0182. `sy11a-value-object` and `sy11a-aggregate` emit no marker. Run one of them first, in a namespace
without the marker, and the build fails with `CS0246: The type or namespace name 'IValueObject' could not be found`;
the fix is `sy11a-module --shape value-object` (or `--shape aggregate`) in that folder.

Pass `-n` to name the type. Without it, `sy11a-value-object`, `sy11a-aggregate`, `sy11a-command` and `sy11a-query`
use their default names (`ValueObject`, `Aggregate`, `Command`, `Query`); `sy11a-module` takes the folder's name.

## The namespace

The namespace is the project's `RootNamespace` plus the folder you run `dotnet new` in, relative to the project
(`Acme.Shop` in the project folder, `Acme.Shop.Orders` in `Orders/`). Dots in folder names stay. `--namespace` overrides it.

Limits, and what to do:

- **`-o <dir>` is not folded in.** The template sees the folder you run `dotnet new` from, not the output folder.
  Run `dotnet new` from the target folder, or pass `--namespace` with the namespace that folder needs.
- **No `PWD` (cmd.exe, PowerShell).** The namespace is the `RootNamespace` alone. In a subfolder, pass `--namespace`.
- **A symlinked folder, or a `PWD` that a launcher did not update**, gives the `RootNamespace` or a wrong folder
  namespace. Pass `--namespace`.
- **A folder name that is not a C# identifier** (`2nd`, `Sub-x`, `my folder`) gives the `RootNamespace` alone, because
  IDE0130 does not check such folders and `_` replacements would fail CA1707. Pass `--namespace`.
- **C# keywords** used as folder names are not escaped. Pass `--namespace`.

A wrong namespace does not pass silently: IDE0130 or the compiler reports it. A folder that is not an identifier is the exception, because IDE0130 does not check it; the RootNamespace there is deliberate.

The project must be restored: in a project that was never restored, `dotnet new` refuses and says to run
`dotnet restore`.
