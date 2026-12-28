import assert from 'node:assert/strict'
import { readFileSync } from 'node:fs'
import test from 'node:test'
import { contributors } from './contributors.ts'

const changelog = readFileSync(new URL('../../../CHANGELOG.md', import.meta.url), 'utf8')
// A profile link ends at the login; links to a repository, issue or pull request carry on past it.
const creditedInChangelog = [...changelog.matchAll(/\]\(https:\/\/github\.com\/([A-Za-z0-9-]+)\)/g)].map((match) => match[1])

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
