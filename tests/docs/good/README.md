# Good

See [the guide](docs/guide.md), [the decision](docs/adr/0001-use-x.md) and [plan files](docs/plan-files.md),
`docs-check.cs`
keeps the opening hook to one paragraph.

```sh
cat ../../outside.md # [x](../../nope.md)
```

Follow-up prose after an opening fenced code block does not split the hook.
