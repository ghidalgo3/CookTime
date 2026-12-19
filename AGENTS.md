# CookTime development instructions

## Keep REST and MCP synchronized

- For every added, changed, or removed REST endpoint, check the [MCP tool contract](docs/mcp.md). Include changes to shared DTOs, validation, permissions, defaults, error responses, SQL functions, and side effects. Evaluate new endpoints for agent use. Keep the initial catalog to the four documented tools unless the requested scope changes.
- Update the contract and its acceptance cases alongside REST changes. Update the affected tools, schemas, annotations, server instructions, and parity tests in the same change. Check the reverse direction when editing MCP.
- Share application handlers and validation between REST and MCP. Keep caller identity, authorization, and side effects in the shared path. Never accept the acting user or privileges from tool input.
- Run the relevant REST and MCP tests, including permission failures for mutations. In the change summary, state which tools were affected, what was verified, and any untested behavior. If REST changes have no MCP impact, briefly explain why.
