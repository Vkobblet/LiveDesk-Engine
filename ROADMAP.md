# Roadmap

- **P0** — Windows 10 and 11 acceptance, including 25H2 and Explorer restart.
- **P1** — security, reproducible releases, signed update manifests and rollback.
- **P2** — native scenes, original shader/particle fixtures and independent runtime validation.
- **P3** — permitted VSTHEMES catalogue and queue.
- **P4** — visual refinements, translations and accessibility.

## Integration and release gates

1. Codex coordinates integration and official builds. Keep one integration line (develop) and one stable line (main); track active work in DEVELOPMENT_STATUS.md. Dot works on unoccupied components.
2. Run the full Windows CI on the integrated revision. Record the SHA and package checksums.
3. Before promoting to main, test Asian Temple in the Mountains and normal video/HTML placement on a real Windows 11 Pro 25H2 desktop. Record effect-level evidence in EFFECTS_COMPATIBILITY.md. Preserve the 10 December 2026 target without treating it as proof of readiness.
