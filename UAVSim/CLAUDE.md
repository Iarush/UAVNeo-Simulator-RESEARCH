## graphify

`graphify-out/` is a generated, git-ignored knowledge graph of this project, so it exists only on machines where it was built. If `graphify-out/graph.json` is missing or `graphify` isn't installed, use normal search.

When the graph exists:
- `graphify query "<question>"` suits broad codebase questions, `graphify path "<A>" "<B>"` relationships, and `graphify explain "<concept>"` single concepts. Each returns a small scoped subgraph.
- `graphify-out/wiki/index.md`, if present, is for broad navigation. `graphify-out/GRAPH_REPORT.md` is large; use it for whole-architecture reviews.
- After changing code, run `graphify update .` to keep the graph current (AST only, no API cost).
