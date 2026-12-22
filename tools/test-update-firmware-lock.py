#!/usr/bin/env python3
"""Tests tools/update-firmware-lock.py without the network and without GitHub (#21).

The workflow that uses it runs only weekly on main, so CI proves the logic here: which locks are
refused, the 7 day wait, and what the bot does to its branch and pull request (against a fake API).
Usage: python3 tools/test-update-firmware-lock.py
"""
import base64
import datetime
import importlib.util
import json
import pathlib
import unittest

HERE = pathlib.Path(__file__).resolve().parent
spec = importlib.util.spec_from_file_location('update', HERE / 'update-firmware-lock.py')
update = importlib.util.module_from_spec(spec)
spec.loader.exec_module(update)

LOCK = (HERE.parent / update.LOCK).read_bytes().decode('ascii')
ENTRIES, _ = update.parse(LOCK)
MANIFEST = (HERE.parent / update.MANIFEST).read_text(encoding='utf-8')
BOARD = 'waveshare/esp32_s3_touch_amoled_1_8'
LVGL, USB = 'lvgl/lvgl', 'espressif/usb'
NEW_HASH = 'ab' * 32
NOW = datetime.datetime(2030, 1, 31, tzinfo=datetime.timezone.utc)


def bump(text, component, version, digest=NEW_HASH):
    """Moves one component of the lock to another version and hash."""
    old_version, old_hash, _ = ENTRIES[component]
    start = text.index(f'  {component}:\n')
    end = text.index(f'    version: {old_version}\n', start)
    entry = text[start:end].replace(old_hash, digest)
    return text[:start] + entry + f'    version: {version}\n' + text[end + len(f'    version: {old_version}\n'):]


def registry(created='2030-01-01T00:00:00+00:00', digest=NEW_HASH, yanked=None):
    return lambda component: {'versions': [
        {'version': '99.0.0', 'component_hash': digest, 'created_at': created, 'yanked_at': yanked}]}


class Compare(unittest.TestCase):
    def compare(self, new, lookup=None):
        new = new if isinstance(new, bytes) else new.encode()
        return update.compare(LOCK, new, MANIFEST, lookup or registry(), NOW)

    def refused(self, reason, new, lookup=None):
        with self.assertRaisesRegex(update.Stop, reason):
            self.compare(new, lookup)

    def test_unchanged(self):
        self.assertEqual(self.compare(LOCK), [])

    def test_update(self):
        new = bump(bump(LOCK, LVGL, '99.0.0'), USB, '99.0.0')
        self.assertEqual([c[0] for c in self.compare(new)], [USB, LVGL])

    def test_waits_for_all_when_one_is_young(self):
        young = registry(created='2030-01-25T00:00:00+00:00')
        self.assertEqual(self.compare(bump(LOCK, LVGL, '99.0.0'), young), [])

    def test_hash_not_in_registry(self):
        self.refused('hash that the registry lists', bump(LOCK, LVGL, '99.0.0'), registry(digest='cd' * 32))

    def test_version_not_in_registry(self):
        self.refused('hash that the registry lists', bump(LOCK, LVGL, '98.0.0'))

    def test_withdrawn(self):
        self.refused('withdrawn', bump(LOCK, LVGL, '99.0.0'), registry(yanked='2030-01-02'))

    def test_downgrade(self):
        self.refused('go back', bump(LOCK, LVGL, '0.0.1'))

    def test_other_hash_for_the_same_version(self):
        self.refused('another entry', bump(LOCK, LVGL, ENTRIES[LVGL][0]))

    def test_foreign_dependency_in_an_unchanged_component(self):
        new = bump(LOCK, LVGL, '99.0.0').replace('    - name: idf\n', '    - name: evil/pkg\n      version: \'*\'\n    - name: idf\n', 1)
        self.refused('another entry', new)

    def test_exactly_pinned_component_moved(self):
        self.refused('pinned exactly', bump(LOCK, BOARD, '99.0.0'))

    def test_open_quote(self):
        self.assertIn('      - if: idf', LOCK)
        self.refused('unknown form', LOCK.replace('      - if: idf', "      - if: 'idf", 1))
        self.refused('unknown form', LOCK.replace("      version: '>=4.1'", "      version: '>=4.1", 1))

    def test_component_added_or_dropped(self):
        self.refused('set of components', LOCK.replace(f'  {USB}:\n', '  evil/usb:\n', 1))

    def test_other_parts_changed(self):
        for old, new in (('target: esp32s3', 'target: esp32'), ('type: idf\n    version: ', 'type: idf\n    version: 9'),
                         ('\nmanifest_hash: ', '\nmanifest_hash: 0'), ('\ntarget:', '\nextra: 1\ntarget:')):
            self.assertIn(old, LOCK)
            self.refused('besides the components', LOCK.replace(old, new, 1))

    def test_other_source(self):
        self.refused('unknown form', LOCK.replace('registry_url: https://components.espressif.com', 'registry_url: https://example.com', 1))
        self.refused('unknown form', LOCK.replace('    source:\n', '    source:\n      path: /tmp\n', 1))

    def test_hostile_text(self):
        self.refused('not X.Y.Z', bump(LOCK, LVGL, '9.9.9|@someone'))
        self.refused('unknown form', bump(LOCK, LVGL, '99.0.0\n    ::error::x'))
        self.refused('two versions', bump(LOCK, LVGL, '99.0.0\n    version: 99.0.0'))
        self.refused('ASCII', LOCK.encode() + b'\xff')
        self.refused('too large', LOCK.encode() + b'\n' * update.MAX_BYTES)
        self.refused('set of components', LOCK.replace('\n', '\r\n'))

    def test_body_names_versions(self):
        text = update.body(self.compare(bump(LOCK, LVGL, '99.0.0')))
        self.assertIn(f'| `{LVGL}` | {ENTRIES[LVGL][0]} | 99.0.0 |', text)
        self.assertIn('Approve workflows to run', text)
        self.assertTrue(text.isascii())

    def test_exact_pin(self):
        manifest = '  idf: "==6.1.1"\n  a/b: "==1.0.0"\n  c/d: ">=1.0.0"\n'
        self.assertEqual(update.newer_than_pinned(manifest, registry(), NOW), [('a/b', '1.0.0', '99.0.0')])
        young = registry(created='2030-01-25T00:00:00+00:00')
        self.assertEqual(update.newer_than_pinned(manifest, young, NOW), [])


class FakeGitHub:
    """main at m0; the bot branch with its commits, and the pull requests."""

    def __init__(self, authors=None, lock=None, pulls=()):
        self.authors, self.lock, self.pulls, self.writes = authors, lock, list(pulls), []

    @staticmethod
    def commit(who):
        if who == 'amended':
            return {'author': {'login': update.BOT}, 'committer': {'login': 'someone'}}
        return {'author': who and {'login': who}, 'committer': {'login': 'web-flow'}}

    @property
    def head(self):
        return f'b{len(self.authors)}'

    def __call__(self, path, *args, stdin=None):
        if '-X' in args or path == 'graphql':
            return self.write(path, args, stdin)
        assert not args, args
        path = path.removeprefix('repos/o/r/')
        if path == 'git/ref/heads/main':
            return {'object': {'sha': 'm0'}}
        if path.startswith('git/matching-refs/'):
            other = {'ref': f'refs/heads/{update.BRANCH}-2', 'object': {'sha': 'x'}}
            own = {'ref': f'refs/heads/{update.BRANCH}', 'object': {'sha': self.head if self.authors is not None else ''}}
            return [other] if self.authors is None else [other, own]
        if path.startswith('pulls?'):
            assert f'head=o:{update.BRANCH}&' in path, path
            return self.pulls
        if path == f'contents/{update.LOCK}?ref={self.head}':
            return {'content': base64.encodebytes(self.lock).decode()}
        if path == f'compare/m0...{self.head}?per_page=100':
            return {'total_commits': len(self.authors), 'commits': [self.commit(a) for a in self.authors]}
        raise AssertionError(path)

    def write(self, path, args, stdin):
        if path == 'graphql':
            commit = json.loads(stdin)['variables']['input']
            assert commit['branch']['branchName'] == update.BRANCH
            assert [f['path'] for f in commit['fileChanges']['additions']] == [update.LOCK]
            assert 'deletions' not in commit['fileChanges']
            self.writes.append(f'commit on {commit["expectedHeadOid"]}')
            return {}
        path = path.removeprefix('repos/o/r/')
        self.writes.append(f'{args[args.index("-X") + 1]} {path}')
        if path == 'git/refs':
            assert f'ref=refs/heads/{update.BRANCH}' in args and 'sha=m0' in args
        if path == 'pulls':
            assert json.loads(stdin)['head'] == update.BRANCH and json.loads(stdin)['base'] == 'main'
        return {'number': 7}


OPEN_NEW = ['POST pulls', 'POST issues/7/labels']


class Publish(unittest.TestCase):
    def publish(self, api):
        self.message = update.publish(b'new', 'text', 'o/r', api)
        return api.writes

    def pull(self, state, sha='b1', body='text'):
        return {'number': 5, 'state': state, 'head': {'sha': sha}, 'body': body}

    def test_first_run(self):
        self.assertEqual(self.publish(FakeGitHub()), ['POST git/refs', 'commit on m0'] + OPEN_NEW)

    def test_same_lock_pushes_nothing(self):
        self.assertEqual(self.publish(FakeGitHub([update.BOT], b'new', [self.pull('open')])), [])

    def test_same_lock_repairs_the_text_but_keeps_ticked_boxes(self):
        text = f'new table\n{update.TODO}\n- [ ] boot'
        for body, writes in ((text.replace('[ ]', '[x]').replace('\n', '\r\n'), []),
                             (text.replace('new', 'old'), ['PATCH pulls/5']), (None, ['PATCH pulls/5'])):
            api = FakeGitHub([update.BOT], b'new', [self.pull('open', body=body)])
            update.publish(b'new', text, 'o/r', api)
            self.assertEqual(api.writes, writes)

    def test_same_lock_is_fine_after_a_person_updated_the_branch(self):
        self.assertEqual(self.publish(FakeGitHub([update.BOT, 'someone'], b'new', [self.pull('open')])), [])

    def test_closed_by_a_person_stays_closed(self):
        self.assertEqual(self.publish(FakeGitHub([update.BOT], b'new', [self.pull('closed')])), [])

    def test_newer_lock_updates_the_open_pull_request(self):
        writes = self.publish(FakeGitHub([update.BOT], b'old', [self.pull('open')]))
        self.assertEqual(writes, ['commit on b1', 'PATCH pulls/5'])

    def test_newer_lock_after_a_closed_pull_request(self):
        writes = self.publish(FakeGitHub([update.BOT], b'old', [self.pull('closed')]))
        self.assertEqual(writes, ['commit on b1'] + OPEN_NEW)

    def test_branch_without_pull_request(self):
        """An earlier run that could commit but not open the pull request."""
        self.assertEqual(self.publish(FakeGitHub([update.BOT], b'new')), OPEN_NEW)
        self.assertEqual(self.publish(FakeGitHub([], b'main')), ['commit on b0'] + OPEN_NEW)

    def test_never_over_the_commit_of_a_person(self):
        for author in ('someone', None, 'amended'):
            api = FakeGitHub([update.BOT, author], b'old', [self.pull('open', 'b2')])
            with self.assertRaisesRegex(update.Stop, 'someone else pushed'):
                self.publish(api)
            self.assertEqual(api.writes, [])


if __name__ == '__main__':
    unittest.main()
