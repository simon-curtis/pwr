# WI-08: Implement runtime classes and enums

## Outcome

PowerShell class and enum declarations produce usable runtime types with
compatible construction, members, inheritance, visibility, module import, and
REPL rules.

## Current gap

Enums have first-class syntax/bound metadata but no runtime type emission.
`class` remains structurally recognized rather than a complete declaration
model. CLR member access exists only for already-existing .NET types.

## Detailed tasks

- Add recoverable syntax nodes for class modifiers, base/interface list,
  properties, constructors, methods, attributes, `hidden`, and `static`.
- Extend semantic analysis with type declaration order, duplicate/override
  validation, constructor/method overload sets, typed `this`, base calls,
  interface contracts, and circular inheritance diagnostics.
- Define runtime type identity per session/module. Choose a collectible,
  maintained implementation strategy (runtime metadata objects or collectible
  emitted CLR types) and document reflection/serialization consequences.
- Implement instance/static properties, initialization/default values,
  constructors, methods, overload binding, `return` type enforcement, hidden
  member behavior, and static initialization.
- Support single class inheritance, CLR base classes, interfaces, virtual
  override dispatch, `base`, and compatible conversion/casting.
- Emit enum values with default `Int32` or valid explicit integral underlying
  types, implicit/explicit member values, flags behavior where attributed, and
  conversion/string semantics.
- Integrate class types into `TypeSymbol`, casts, `[Type]::new`, `New-Object`,
  catch filters for custom exceptions, module `using module`, completion/hover,
  and serialization.
- Implement PowerShell's session/redefinition restriction: loaded classes have
  stable identity and cannot be casually replaced by `Import-Module -Force`.
- Model runspace affinity and `[NoRunspaceAffinity]` before classes are used by
  parallel jobs/remoting.

## Required tests

- Default/parameterized/overloaded/static constructors and initialization order.
- Typed/untyped properties, static state, methods, overloads, recursion, errors,
  and output-type enforcement.
- CLR base class, PowerShell base class, interface implementation, overrides,
  hidden members, and invalid inheritance.
- Custom exception class thrown and caught by exact/base filter.
- Enum numbering, underlying types, conversions, arrays, switches, and module use.
- Module visibility and `using module`; force reload and REPL redefinition errors.
- Reflection/member catalog and serializer round trips.
- Cross-runspace calls for affinity and no-affinity classes without deadlocks.

## Exit criteria

- Class/enum syntax is no longer generic or interpreter-only.
- Runtime instances work in bytecode, commands, pipelines, modules, jobs, and
  remoting with stable type identity.
- Invalid declarations fail before partial type publication.

## Primary references

- [about_Classes](https://learn.microsoft.com/en-us/powershell/module/microsoft.powershell.core/about/about_classes?view=powershell-7.6)
- [about_Classes_Inheritance](https://learn.microsoft.com/en-us/powershell/module/microsoft.powershell.core/about/about_classes_inheritance?view=powershell-7.6)
- [about_Enum](https://learn.microsoft.com/en-us/powershell/module/microsoft.powershell.core/about/about_enum?view=powershell-7.6)
