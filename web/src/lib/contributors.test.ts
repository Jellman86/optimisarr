import assert from 'node:assert/strict'
import { readFileSync } from 'node:fs'
import test from 'node:test'
import { contributors } from './contributors.ts'

const changelog = readFileSync(new URL('../../../CHANGELOG.md', import.meta.url), 'utf8')
// People are credited as a profile link named after their login, with or without the @. Links to a
// repository, an issue or an organisation are not credits.
function creditedLogins(markdown: string): string[] {
  return [...markdown.matchAll(/\[@?([A-Za-z0-9-]+)\]\(https:\/\/github\.com\/\1\/?\)/gi)].map((match) => match[1])
}
const creditedInChangelog = creditedLogins(changelog)

test('a credit is a profile link named after its login', () => {
  assert.deepEqual(creditedLogins('Thanks to [@one](https://github.com/one) and [two](https://github.com/two/).'), ['one', 'two'])
  assert.deepEqual(creditedLogins('[GitHub Sponsors](https://github.com/sponsors), [PR #1](https://github.com/o/r/pull/1)'), [])
})

test('everyone the changelog credits is on the About page', () => {
  assert.ok(creditedInChangelog.length > 0, 'the changelog credits nobody, so this test checks nothing')
  const listed = new Set(contributors.map((person) => person.login.toLowerCase()))
  const missing = [...new Set(creditedInChangelog)].filter((login) => !listed.has(login.toLowerCase()))
  assert.deepEqual(missing, [])
})

test('nobody is credited twice', () => {
  const logins = contributors.map((person) => person.login.toLowerCase())
  assert.equal(new Set(logins).size, logins.length)
})
