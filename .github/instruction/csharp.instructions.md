# Global C# Coding Standards

This is a project-agnostic C# style guide intended for use across future C# projects, including console apps, libraries, tests, and ASP.NET Core applications. It emphasizes readability, explicit intent, and consistent structure over brevity.

## 1. Core principles

- Prefer code that is easy to scan and easy to modify.
- Prefer explicit, readable logic over clever compact logic.
- Always use braces, even for single-statement conditions.
- Use blank lines to separate logical sections, not just formatting noise.
- Do not let blocks or expressions become visually cramped.
- Prefer guard clauses and early returns over nested branching.
- Use the ternary operator only for a simple condition and two obvious alternatives. Never chain or nest ternaries; use guard clauses, if/else, or switch for multi-step decisions.
- Format boolean conditions explicitly with `== true` or `== false` in `if` and `while` conditions.
- Make validation and failure states explicit.
- Always use `var` for local declarations when the compiler can infer the intended type from the initializer. This includes built-in types, `foreach` variables, `out` variables, and deconstruction.
- Keep an explicit type where inference is not available or would change the intended type, such as a target-typed collection expression or a local intentionally declared as an interface. Keep types explicit in fields, parameters, and return types.
- Keep code consistent within a project, even when a different style would also be valid.

## 2. Brace style

Use braces for every control-flow block, even when the block contains only one statement.

Use Allman-style bracing, with the opening brace on the next line.

```csharp
if (value == null)
{
    throw new ArgumentNullException(nameof(value));
}

if (isReady == true)
{
    Run();
}
else
{
    Wait();
}
```

Do not write:

```csharp
if (value == null) throw new ArgumentNullException(nameof(value));
```

Similarly, empty blocks must still be explicit:

```csharp
public MyClass()
{
}
```

This applies to:
- `if`, `else`, `for`, `foreach`, `while`, `switch`, and `try` blocks
- methods, constructors, and type declarations
- object initializers and lambdas when a body is used

## 3. Guard clauses and early returns

Prefer guard clauses over deeply nested conditionals.

```csharp
public void Process(string? input)
{
    if (string.IsNullOrWhiteSpace(input))
    {
        throw new ArgumentException("Input is required", nameof(input));
    }

    if (IsValid(input) == false)
    {
        return;
    }

    DoWork(input);
}
```

Good practices:
- Validate arguments first.
- Check nulls and invalid states early.
- Return or throw immediately instead of continuing with invalid state.
- Keep each condition in its own block when it represents a distinct validation rule.

Do not build deep chains like:

```csharp
if (x != null)
{
    if (x.IsValid == true)
    {
        if (x.Enabled == true)
        {
            ...
        }
    }
}
```

When a method has multiple validation checks, stack them clearly and read in order.

**Boolean condition formatting:** Keep the condition on one line if the full line fits within 200 columns. If it needs to wrap, put each top-level operand on its own line. Keep the first operand after `if (` and start each continuation line with `&&` or `||`. Do not put multiple top-level operands on the same line in a multiline condition. Preserve grouping and short-circuit evaluation order. A nested expression or an `or` pattern can stay together if it fits on one line.

```csharp
if (firstCondition
    && secondCondition
    && thirdCondition)
{
    // ...
}
```

When writing boolean conditions in control flow, use explicit comparisons:

```csharp
if (isEnabled == true)
{
    Start();
}

if (hasErrors == false)
{
    Continue();
}
```

## 4. Blank lines are structural, not decorative

Use blank lines to separate logical sections of code. This is a major readability rule in the style observed in this codebase.

Use blank lines to separate:
- variable initialization and the logic that acts on it
- validations from main execution logic
- main execution logic from return statements
- related field groups in a type
- distinct sections of a large method

Examples:

```csharp
var user = await _userService.GetCurrentUser();
if (user == null)
{
    throw new InvalidOperationException("User could not be resolved");
}

var roles = await _userService.GetRoles(user.Id);
if (roles.Contains("Admin") == false)
{
    return;
}

RunAdminWorkflow(user);
return;
```

A blank line before `return` is encouraged when the method has meaningful preceding work.

Do not allow code to become scrunched together. If multiple statements are conceptually separate, give them visual breathing room.

### Rule of thumb

- First statement in a new method or block does not need a leading blank line.
- Subsequent independent logic blocks should be separated by a blank line.
- Repeated guard clauses may be adjacent when they are all part of the same validation block.
- Distinct stages of work should usually be separated by a blank line.

## 5. Naming

Follow standard C# naming conventions:

- PascalCase for types, methods, properties, constants, enums
- camelCase for parameters and local variables
- `_camelCase` for private fields when used in the project
- PascalCase for constants
- `s_camelCase` for private and internal static fields; `_camelCase` for private and internal instance fields

Examples:

```csharp
private readonly ILogger _logger;

public string FullName { get; set; }

public void SetName(string newName)
{
    ...
}
```

Prefer descriptive names that explain intent.

Avoid vague names like `data`, `things`, `obj`, `tmp` unless the scope is extremely narrow and obvious.

## 6. Method structure

Use standard block bodies for methods and local functions. An expression body is acceptable when the body is directly a `switch` expression. Expression-bodied properties are fine.

Most methods should follow a consistent shape:

1. Validate inputs / check state.
2. Prepare local variables or queries.
3. Perform the core work.
4. Return or throw as appropriate.

Example:

```csharp
public async Task<bool> CanAccess(int userId, int resourceId)
{
    if (userId <= 0)
    {
        throw new ArgumentOutOfRangeException(nameof(userId));
    }
    if (resourceId <= 0)
    {
        throw new ArgumentOutOfRangeException(nameof(resourceId));
    }

    var permissions = await _permissionService.GetPermissionsForUser(userId);
    if (permissions == null)
    {
        return false;
    }

    return permissions.Contains(resourceId);
}
```

This pattern keeps validation, working state, and return behavior easy to follow.

### C# method declaration formatting

- Keep the entire method signature on one line if it fits within the project's line-length limit (about 200 columns).
- If the signature needs to wrap, break immediately after the opening `(` and put exactly one parameter on each line, including the first.
- Indent each parameter one level relative to the declaration. Keep each parameter's type, name, and default value together.
- Leave the closing `)` on the last parameter's line. Put the opening `{` on the next line, aligned with the method declaration.

```csharp
public async Task<CapabilityResponse> SendCapabilityAsync(
    RegionCapabilities grants,
    string name,
    HttpMethod method,
    CancellationToken ct,
    string? resource = null)
{
    // Method body
}
```

## 7. Null checks and explicit failure states

Do not rely on hidden null behavior when a value is required.

Use explicit checks for required values.

```csharp
if (item == null)
{
    throw new InvalidOperationException("Item is not available");
}
```

For EF Core or long-lived object graphs, checked nulls and "not loaded" states are especially useful when code depends on navigation properties or collections being present.

Use narrow, specific exceptions where practical.

## 8. Object creation and initialization

Object initialization should be explicit and readable.

Use multi-line initializers for anything non-trivial.

```csharp
var request = new CreateUserRequest
{
    FirstName = firstName,
    LastName = lastName,
    Email = email,
    IsActive = true,
};
```

For more complex object creation with nested values:

```csharp
var order = new Order
{
    CustomerId = customerId,
    Status = OrderStatus.Pending,
    Items = new List<OrderItem>
    {
        new()
        {
            ProductId = productId,
            Quantity = quantity,
        },
    },
};
```

Rules:
- Keep one property or item per line when the initializer is longer than a single expression.
- Use a trailing comma on the last item when appropriate.
- Do not compress object constructors onto a single line if it reduces readability.

## 9. LINQ and query formatting

When a query is more than a simple single expression, format it as a vertical fluent chain.

```csharp
var result = await _context
    .Users
    .Where(u => u.IsActive == true)
    .OrderBy(u => u.LastName)
    .Select(u => new
    {
        u.Id,
        u.Email,
    })
    .ToListAsync();
```

Rules:
- Put the root collection on its own line.
- Place each chained call on its own line.
- Keep projection objects multi-line when they contain multiple members.
- Use a short consistent lambda parameter name such as `n` or `x` where the context is obvious.

Avoid dense one-line LINQ chains when they are hard to parse.

## 10. Switch statements and branching

Switch statements should be clear and explicit.

```csharp
switch (status)
{
    case Status.Pending:
        return "Waiting";
    case Status.Active:
        return "Running";
    default:
        return "Unknown";
}
```

Prefer explicit cases over clever fall-through unless the pattern intentionally uses it.

Do not over-nest `if` statements when a `switch`, guard clause, or small helper method would be clearer.

## 11. Comments

Comments should answer the question "why" rather than "what".

Good comments:
- explain business or security reasoning
- explain a non-obvious workaround
- mark a known limitation or TODO near the affected code

Bad comments:
- restating obvious code
- commenting every line
- large block comments that duplicate the code itself

Example:

```csharp
// This operation must happen after validation to avoid partially updated state.
```

Use sparse comments, not comment-heavy code.

## 12. Avoid cramming and over-compression

This is one of the strongest standards in the observed codebase.

Avoid:
- single-line `if` statements without braces
- multiple unrelated statements on one line
- long nested conditions with no visual separation
- series of expressions squeezed together with no breathing room
- object initializers or LINQ expressions compressed into a single line when readability suffers

Prefer:
- one statement per line where practical
- structured blocks with whitespace guidance
- a little more vertical space for clarity

The rule is simple: if the code is hard to scan at a glance, it is too compressed.

## 13. Scope note for ASP.NET Core and framework-heavy projects

This guide is intentionally generic. If the project is an ASP.NET Core application, these conventions still apply, but you may add additional framework-specific rules such as:
- controller action patterns
- dependency injection conventions
- API request/response model requirements
- database/query layering conventions
- authorization and validation patterns

Those are project- or framework-specific extensions, not replacements for the base C# conventions above.

## 14. Quick checklist

Before finishing code, check:
- Are all control-flow blocks wrapped in braces?
- Are there clear guard clauses instead of deep nesting?
- Are blank lines separating logical sections rather than random spacing?
- Are complex object initializers and LINQ chains formatted vertically?
- Is there any code that feels cramped, dense, or visually over-compressed?
- Are comments explanatory and minimal?
- Does the code read in a linear, easy-to-scan fashion?

This set of rules gives you consistent, readable C# code across projects without hard-wiring project-specific folder naming or app architecture.
