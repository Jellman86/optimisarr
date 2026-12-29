export type Contributor = { login: string; role: 'maintainer' | 'code' | 'testing' }

// People credited on the About page, excluding bots. contributors.test.ts fails when the changelog
// credits somebody who is missing here.
export const contributors: ReadonlyArray<Contributor> = [
  { login: 'Jellman86', role: 'maintainer' },
  { login: 'smidley', role: 'code' },
  { login: 'Sonnyvitus', role: 'code' },
  { login: 'gnolnos', role: 'code' },
  { login: 'ModestoHagney', role: 'code' },
  { login: 'arbaleast', role: 'code' },
  { login: 'balfourwong', role: 'code' },
  { login: 'snellejelle99', role: 'code' },
  { login: 'skeketo', role: 'testing' },
  { login: 'maxs-rose', role: 'testing' },
  { login: 'Blorti', role: 'testing' },
  { login: 'SickProdigy', role: 'testing' },
  // Reported #589, which the changelog mentions by number only.
  { login: 'shapeshiftyr', role: 'testing' },
]
