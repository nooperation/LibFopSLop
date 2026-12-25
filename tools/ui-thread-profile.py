"""Where the UI thread of a dotnet-trace recording spent its time.

  dotnet-trace collect -p <pid> --duration 00:00:20 -o x.nettrace
  dotnet-trace convert x.nettrace --format Speedscope -o x
  python tools/ui-thread-profile.py x.speedscope.json [how many]

Lists functions by the time they or something they called ran (waiting left out), and the same for the leaves.
"""
import collections
import json
import sys


def main(path, most):
    data = json.load(open(path, encoding='utf-8'))
    names = [frame['name'] for frame in data['shared']['frames']]
    for profile in data['profiles']:
        used = {event['frame'] for event in profile['events']}
        if any('Program.Main' in names[index] for index in used):
            break
    else:
        sys.exit('No UI thread in this recording.')

    inclusive, leaves = collections.Counter(), collections.Counter()
    stack, last = [], None
    for event in profile['events']:
        if last is not None and stack:
            took = event['at'] - last
            leaf = names[stack[-1]]
            shown = [names[index] for index in stack]
            if leaf in ('UNMANAGED_CODE_TIME', 'CPU_TIME') and len(shown) > 1:
                leaf = f'{shown[-2]} [{leaf}]'
            if any('WaitForWork' in name or 'GetMessage' in name or 'MsgWait' in name or 'WaitHandle.Wait' in name for name in shown[-4:]) is False:
                leaves[leaf] += took
                for name in set(shown):
                    inclusive[name] += took
        last = event['at']
        if event['type'] == 'O':
            stack.append(event['frame'])
        else:
            stack.pop()

    for title, table in (('Inclusive', inclusive), ('Leaves', leaves)):
        print(f'{title} (ms)')
        for name, took in table.most_common(most):
            print(f'{took:9.0f}  {name[:170]}')


if __name__ == '__main__':
    main(sys.argv[1], int(sys.argv[2]) if len(sys.argv) > 2 else 40)
