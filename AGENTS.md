# C# Conventions

- Save new `.cs` files as UTF-8 with BOM and LF. Preserve existing encoding, BOM and LF. Avoid unrelated formatting.
- Use `PascalCase` for public and protected types, methods and properties. Use `camelCase` for private methods and `_camelCase` for private and protected fields. Match nearby `private const` casing. Avoid internal underscores in production names.
- In new test classes, use `TestNameTest` for `[Fact]` and `TestNameTests` for `[Theory]` without underscores. Preserve existing `*Facts` and `Method_Scenario_Expected` conventions.
- Use `var` when the right-hand type is apparent. Keep `csharp_style_var_* = false:silent`. Use block-scoped namespaces unless the file uses a file-scoped namespace.
- Prefer expression-bodied properties and lambdas. Keep short statements and arguments on one line. Reuse a local after validation for repeated expressions.
- Always brace `if`, `else`, `for`, `foreach`, `while` and `do`. Use Allman braces or single-line guard clauses.
- Comment only non-obvious logic.
