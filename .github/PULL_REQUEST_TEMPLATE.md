## What this changes

The pull request title becomes the release note: one line that says what users get. Do not edit CHANGELOG.md.

<!-- What a user or reviewer would see, in a few sentences. -->

## Provenance (required)

- [ ] Everything in this change is my own work, written from specs and the libraries in docs/references.md.
- [ ] This change contains no wrapped native code and no new package references in `src/` beyond the approved ones in `docs/references.md`.

Sources used (spec sections, papers, reference libraries from docs/references.md):

<!-- e.g. "PNG spec section 9.4 (filter type 4 Paeth)", "fast_image_resize convolution layout (idea only)" -->

If any code was translated closely from a permissive library, name it here and confirm its notice was added to THIRD-PARTY-NOTICES.md:

## Testing

- [ ] Unit tests added or updated
- [ ] Benchmarks run (required for hot code); paste the before and after table:

## Checklist

- [ ] Every commit is signed off (`git commit -s`)
- [ ] Public API changes are documented and listed in `PublicAPI.Unshipped.txt`
