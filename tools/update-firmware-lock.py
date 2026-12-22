#!/usr/bin/env python3
"""Turns a freshly resolved firmware/dependencies.lock into the update pull request (#21).

Used by .github/workflows/firmware-components.yml, in two steps:

  check <new lock> <out dir>   No token. Treats the new lock as hostile, because third-party CMake
                               code ran in the job that wrote it. Writes <out dir>/dependencies.lock
                               and body.md only when there is an update to propose.
  publish <out dir>            Needs GH_TOKEN and GITHUB_REPOSITORY. Commits the lock to the one bot
                               branch and opens or updates the one pull request.

check accepts a lock only if it differs from the committed one in nothing but newer versions of the
components that are already in it, with the hash that the ESP Component Registry lists for that
version. A new or dropped component stops it: that is an update for a person. It waits while any
new version is younger than 7 days.

publish never forces, merges, approves or touches another branch. It stops when the branch carries
a commit that is not the bot's own.

Exit codes: 0 done or nothing to do, 1 a person has to look.
"""
import base64
import datetime
import json
import os
import re
import subprocess
import sys
import urllib.request

LOCK = 'firmware/dependencies.lock'
MANIFEST = 'firmware/main/idf_component.yml'
BRANCH = 'bot/firmware-components'
BOT = 'github-actions[bot]'
TITLE = 'build(deps): update the firmware components'
MAX_BYTES = 100_000
WAIT = datetime.timedelta(days=7)
REGISTRY = 'https://components.espressif.com'

NAME = r'[a-z0-9_-]+/[a-z0-9_-]+'
VERSION = re.compile(r'(\d{1,5})\.(\d{1,5})\.(\d{1,5})(?:~(\d{1,5}))?')
# Quotes only in pairs, or one entry could swallow the next for a real YAML parser
RANGE = r"(?:'[0-9.*~^<>=!, ]+'|[0-9~^<=][0-9.*~^<>=!, ]*)"
# Every line a component entry may consist of, besides its version and hash lines
ENTRY_LINES = [re.compile(p) for p in (
    r'    dependencies:',
    rf'    - name: (idf|{NAME})',
    rf'      registry_url: {REGISTRY}/?',
    r'      require: (private|public)',
    r'      rules:',
    r"      - if: [A-Za-z$(][A-Za-z0-9_ .$(){}<>=!&|'\"~^-]*",
    rf'      version: {RANGE}',
    r'    source:',
    r'      type: service',
    r'    targets:',
    r'    - (esp32[a-z0-9]*|linux)',
)]


class Stop(Exception):
    """A person has to look; the message says why."""


def version_key(text):
    match = VERSION.fullmatch(text)
    if not match:
        raise Stop('a component version is not X.Y.Z or X.Y.Z~N')
    return tuple(int(part or 0) for part in match.groups())


def parse(text):
    """Returns ({component: (version, hash, whole entry)}, everything that is no component entry)."""
    entries, rest, name = {}, [], None
    for line in text.split('\n'):
        head = re.fullmatch(rf'  ({NAME}):', line)
        if head:
            name = head[1]
            if name in entries:
                raise Stop('a component is listed twice')
            entries[name] = {'text': ''}
        elif name and line.startswith('    '):
            entries[name]['text'] += line + '\n'
            field = re.fullmatch(r'    (version|component_hash): (\S+)', line)
            if field:
                if field[1] in entries[name]:
                    raise Stop('a component has two versions or hashes')
                entries[name][field[1]] = field[2]
            elif not any(p.fullmatch(line) for p in ENTRY_LINES):
                raise Stop('a component entry has a line of an unknown form')
        else:
            name = None
            rest.append(line)
    result = {}
    for component, fields in entries.items():
        if not re.fullmatch(r'[0-9a-f]{64}', fields.get('component_hash', '')):
            raise Stop('a component has no valid hash')
        version_key(fields.get('version', ''))
        result[component] = (fields['version'], fields['component_hash'], fields['text'])
    return result, rest


def registry(component):
    request = urllib.request.Request(f'{REGISTRY}/api/components/{component}', headers={'User-Agent': 'curl/8'})
    with urllib.request.urlopen(request, timeout=30) as response:
        return json.load(response)


def exact_pins(manifest):
    return re.findall(rf'^  ({NAME}): "==([^"]+)"', manifest, re.M)


def compare(old_text, new_bytes, manifest, lookup=registry, now=None):
    """Returns the list of (component, old version, new version), or raises Stop."""
    now = now or datetime.datetime.now(datetime.timezone.utc)
    if len(new_bytes) > MAX_BYTES:
        raise Stop('the new lock is too large')
    try:
        new_text = new_bytes.decode('ascii')
    except UnicodeDecodeError:
        raise Stop('the new lock is not plain ASCII') from None
    old, old_rest = parse(old_text)
    new, new_rest = parse(new_text)
    # Names from the new lock are printed only after this: they are then names of the old one
    if set(new) != set(old):
        raise Stop('the set of components changed; run idf.py update-dependencies by hand')
    if new_rest != old_rest:
        raise Stop('something besides the components changed (ESP-IDF, target or manifest)')

    changes, waiting = [], []
    for component in sorted(new):
        (before, _, old_entry), (after, new_hash, new_entry) = old[component], new[component]
        if before == after:
            if old_entry != new_entry:
                raise Stop(f'{component} {before} has another entry than before')
            continue
        if component in dict(exact_pins(manifest)):
            raise Stop(f'{component} moved from {before} to {after} although it is pinned exactly')
        if version_key(after) < version_key(before):
            raise Stop(f'{component} would go back from {before} to {after}; was {before} withdrawn?')
        listed = [v for v in lookup(component)['versions'] if v['version'] == after]
        if len(listed) != 1 or listed[0]['component_hash'] != new_hash:
            raise Stop(f'{component} {after} does not have the hash that the registry lists')
        if listed[0].get('yanked_at'):
            raise Stop(f'{component} {after} is withdrawn in the registry')
        created = datetime.datetime.fromisoformat(listed[0]['created_at'])
        if now - created < WAIT:
            waiting.append(f'{component} {after} (published {created.date()})')
        changes.append((component, before, after))
    if waiting:
        print('waiting until 7 days old: ' + ', '.join(waiting))
        return []
    return changes


def newer_than_pinned(manifest, lookup=registry, now=None):
    """update-dependencies never moves an exact pin, so newer versions of those are only reported."""
    now = now or datetime.datetime.now(datetime.timezone.utc)
    found = []
    for component, pin in exact_pins(manifest):
        old_enough = [v['version'] for v in lookup(component)['versions']
                      if VERSION.fullmatch(v['version']) and not v.get('yanked_at')
                      and now - datetime.datetime.fromisoformat(v['created_at']) >= WAIT]
        newest = max(old_enough, key=version_key, default=pin)
        if version_key(newest) > version_key(pin):
            found.append((component, pin, newest))
    return found


TODO = '**Before the merge**'


def body(changes):
    rows = '\n'.join(f'| `{c}` | {a} | {b} |' for c, a, b in changes)
    return f'''The weekly run found newer firmware components within the version ranges.

| Component | From | To |
|---|---|---|
{rows}

Only `{LOCK}` changes. Every new version is at least 7 days old and has the hash that the ESP Component Registry lists.

{TODO}

1. Read the changelogs of these components on [components.espressif.com]({REGISTRY}).
2. Click "Approve workflows to run" and wait until all checks are green. GitHub asks for this again after every update of this pull request.
3. Flash the `firmware` artifact of that CI run and test on the board:
   - [ ] boot screen, then 00:00 with crisp digits
   - [ ] tap to start, pause and resume; the reset works
   - [ ] with the laptop program: auto start, colour changes, notes time; pull the cable and plug it in again
   - [ ] screen saver after 5 minutes without a running clock; a touch wakes it
   - [ ] a clock of at least 30 minutes without a freeze or restart

Close this pull request to skip these versions; the next newer version opens a new one. The bot stops updating the branch as soon as someone else has pushed to it.

Opened by `.github/workflows/firmware-components.yml`
'''


def gh(*args, stdin=None):
    done = subprocess.run(['gh', 'api', *args], input=stdin, capture_output=True, text=True)
    if done.returncode:
        raise Stop('GitHub refused a request: ' + ' '.join(done.stderr.split())[:300])
    return json.loads(done.stdout) if done.stdout.strip() else None


def publish(lock, text, repo, api=gh):
    base = f'repos/{repo}'
    main = api(f'{base}/git/ref/heads/main')['object']['sha']
    # matching-refs answers with an empty list instead of an error when the branch is missing
    refs = [r for r in api(f'{base}/git/matching-refs/heads/{BRANCH}') if r['ref'] == f'refs/heads/{BRANCH}']
    head = refs[0]['object']['sha'] if refs else None

    pulls = []
    if head:
        pulls = api(f'{base}/pulls?state=all&base=main&head={repo.split("/")[0]}:{BRANCH}&per_page=100')
        current = base64.b64decode(api(f'{base}/contents/{LOCK}?ref={head}')['content'])
        if current == lock:
            for pull in pulls:
                if pull['state'] == 'open':
                    # An earlier run may have pushed and then failed to update the text. Only the
                    # part above the checklist counts: a person ticks the boxes below it
                    if text.split(TODO)[0] not in (pull['body'] or '').replace('\r\n', '\n'):
                        api(f'{base}/pulls/{pull["number"]}', '-X', 'PATCH', '--input', '-', stdin=json.dumps({'body': text}))
                    return 'the open pull request already has this lock, nothing pushed'
            if any(p['head']['sha'] == head for p in pulls):
                return 'the pull request with this lock was closed, nothing pushed'
        else:
            commits = api(f'{base}/compare/{main}...{head}?per_page=100')
            if commits['total_commits'] > len(commits['commits']):
                raise Stop(f'too many commits on {BRANCH} to check')
            # Commits made through the API have the committer web-flow; an amended or rebased one
            # keeps the bot as author but not that
            if any(((c['author'] or {}).get('login'), (c['committer'] or {}).get('login')) != (BOT, 'web-flow')
                   for c in commits['commits']):
                raise Stop(f'someone else pushed to {BRANCH}, so the bot leaves it alone; '
                           'merge or close its pull request and delete the branch')
    else:
        api(f'{base}/git/refs', '-X', 'POST', '-f', f'ref=refs/heads/{BRANCH}', '-f', f'sha={main}')
        head, current = main, None

    if current != lock:
        # expectedHeadOid: GitHub refuses the commit if anyone pushed since the check above
        query = 'mutation($input: CreateCommitOnBranchInput!) { createCommitOnBranch(input: $input) { commit { oid } } }'
        commit = {
            'branch': {'repositoryNameWithOwner': repo, 'branchName': BRANCH},
            'expectedHeadOid': head,
            'message': {'headline': TITLE + ' (#21)'},
            'fileChanges': {'additions': [{'path': LOCK, 'contents': base64.b64encode(lock).decode()}]},
        }
        api('graphql', '--input', '-', stdin=json.dumps({'query': query, 'variables': {'input': commit}}))

    fields = json.dumps({'title': TITLE, 'body': text})
    opened = [p for p in pulls if p['state'] == 'open']
    if opened:
        number = opened[0]['number']
        api(f'{base}/pulls/{number}', '-X', 'PATCH', '--input', '-', stdin=fields)
        return f'pull request {number} updated'
    fields = json.dumps({'title': TITLE, 'body': text, 'head': BRANCH, 'base': 'main'})
    number = api(f'{base}/pulls', '-X', 'POST', '--input', '-', stdin=fields)['number']
    # Same label as Dependabot, for the grouping in the release notes
    api(f'{base}/issues/{number}/labels', '-X', 'POST', '-f', 'labels[]=dependencies')
    return f'pull request {number} opened'


def main(args):
    if len(args) == 3 and args[0] == 'check':
        with open(LOCK, encoding='ascii', newline='') as file:
            old = file.read()
        with open(args[1], 'rb') as file:
            new = file.read(MAX_BYTES + 1)
        with open(MANIFEST, encoding='utf-8') as file:
            manifest = file.read()
        for component, pin, newest in newer_than_pinned(manifest):
            print(f'::warning file={MANIFEST}::{component} is pinned to {pin}, {newest} is out; raising the pin is manual')
        changes = compare(old, new, manifest)
        if not changes:
            print('no update to propose')
            return
        for component, before, after in changes:
            print(f'{component} {before} -> {after}')
        os.makedirs(args[2])
        with open(os.path.join(args[2], 'dependencies.lock'), 'wb') as file:
            file.write(new)
        with open(os.path.join(args[2], 'body.md'), 'w', encoding='ascii') as file:
            file.write(body(changes))
    elif len(args) == 2 and args[0] == 'publish':
        with open(os.path.join(args[1], 'dependencies.lock'), 'rb') as file:
            lock = file.read()
        with open(os.path.join(args[1], 'body.md'), encoding='ascii') as file:
            text = file.read()
        print(publish(lock, text, os.environ['GITHUB_REPOSITORY']))
    else:
        sys.exit(__doc__)


if __name__ == '__main__':
    try:
        main(sys.argv[1:])
    except Stop as stop:
        sys.exit(f'::error::firmware components: {stop}')
