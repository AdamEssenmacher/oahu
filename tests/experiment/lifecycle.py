"""Print fixed stage names and timings. Never print runner or simulator messages."""
from datetime import datetime, timezone, timedelta
from pathlib import Path
import re
import sys

APP = 'com.adamessenmacher.oahu.referenceapp'
TARGETS = {'testAdaptiveEditorAndSession', 'testShareExtension', 'testTitleSettlementAndSave',
           'testTwoVisitsShareAFavoriteButKeepTheirOwnHistory'}
CLOCK = '%Y-%m-%d %H:%M:%S.%f'
ACTION = [('Launch '+APP, 'launch'), ('Terminate '+APP, 'terminate'),
          ('Setting up automation session', 'automation'), ('Tap "Projects"', 'projects'),
          ('Pressing Home button','home'), ('Wait for '+APP+' to become Running Background','background-poll'),
          ('Activate '+APP,'activate'), ('Tap "Share task link"', 'sheet'),
          ('Tap "shareCell"', 'cell'), ('Waiting 90.0s for "share.link"', 'link-query'),
          ('Tap "share.note"', 'link-confirmed'), ('Tap "Done"', 'done')]


def plans(name, source):
    if name == 'first-share':
        return ['testShareExtension']
    if name == 'lifecycle':
        return sorted(TARGETS | {'testSelectiveRefusal'})
    if name != 'late-share':
        raise ValueError('Unknown diagnostic')
    # Keep the run-up to first share except for the drag investigation, which stays local.
    names = sorted(re.findall(r'\bfunc (test\w+)\(', source))
    assert len(names) == 36 and 'testShareExtension' in names
    return [n for n in names if n <= 'testShareExtension' and n != 'testMoveOpenTaskAndDeleteSelection']


def stages(lines):
    seen = set()
    for line in lines:
        if not re.match(r'\d{4}-\d\d-\d\d \d\d:\d\d:\d\d\.\d{3} ',line) or 'ReferenceAppTests' in line:
            continue
        share = APP+'.share' in line or 'ShareExtension[' in line
        label = None
        if '[com.apple.ShareSheet:ShareSheet]' in line:
            if ' UIAVC: ready to interact' in line:
                label='sheet-ready'
            elif share and ' Selected activity ' in line:
                label='selected'
            elif share and ' Perform presentation with view controller' in line:
                label='presentation-request'
            elif share and ' Presented view controller' in line:
                label='presented'
        elif share and 'scene content state changed: ready' in line:
            label='scene-ready'
        elif ' ShareExtension[' in line and 'beginning extension request' in line:
            label='extension-request'
        elif ' ShareExtension[' in line and 'Configuring view service scene' in line:
            label='configuring-scene'
        elif 'Application process state changed for '+APP+':' in line and ' SpringBoard[' in line:
            m=re.search(r'visibility: (Background|Foreground)',line)
            if m:
                label=m[1].lower()
        elif APP in line and ' testmanagerd[' in line:
            if 'Launching '+APP in line:
                label='test-launch'
            elif 'Sending terminate request:' in line:
                label='test-terminate'
        elif APP in line and ' runningboardd[' in line:
            prefix = 'extension-' if share else 'app-'
            if 'Creating and launching job for:' in line:
                label=prefix+'create'
            elif 'Full encoding handle' in line:
                m=re.search(r'and pid (\d+)',line)
                if m and (m[1],prefix) not in seen:
                    seen.add((m[1],prefix))
                    label=prefix+'handle'
            elif 'termination reported by launchd' in line:
                label=prefix+('exit-15-0-9' if '(15, 0, 9)' in line else 'other-exit')
            elif 'Removing launch job for:' in line:
                label=prefix+'removed'
        if re.search(r'Unhandled exception|Fatal error:|watchdog transgression|EXC_BAD_ACCESS|EXC_CRASH|SIGABRT|jetsam reason|uncaught exception|Crash report saved',line,re.I):
            label='possible-crash'
        if label:
            yield datetime.strptime(line[:23],CLOCK),label


def report(log, events, expected):
    split=re.split(r"^Test Case '-\[ReferenceAppTests.ReferenceAppTests (test\w+)\]' started\.",log,flags=re.M)
    names=split[1::2]
    starts=[]
    for body in split[2::2]:
        stamp=re.search(r't =\s+([\d.]+)s Start Test at (\d{4}-\d\d-\d\d \d\d:\d\d:\d\d\.\d+)',body)
        if not stamp:
            print('TRACE missing-test-clock')
            return False
        start=datetime.strptime(stamp[2],CLOCK).astimezone(timezone.utc).replace(tzinfo=None)
        starts.append(start-timedelta(seconds=float(stamp[1])))
    print('TRACE cases',len(names),'expected',len(expected),'order',names==expected)
    useful=True
    for i,(name,body) in enumerate(zip(names,split[2::2])):
        result=re.search(r"^Test Case .*' (passed|failed|skipped) \(([\d.]+) seconds",body,re.M)
        if not result or result[1]!='passed':
            useful=False
        if name not in TARGETS:
            continue
        print('TRACE case',name, result[1] if result else 'incomplete',result[2] if result else '-')
        for t,action in re.findall(r't =\s+([\d.]+)s\s+([^\n]+)',body):
            for marker,label in ACTION:
                if action.startswith(marker):
                    print('TRACE test',t,label)
                    break
        if 'does not have a process ID' in body:
            print('TRACE no-process-id')
        for num in re.findall(r'ReferenceAppTests.swift:(\d+): error:',body):
            print('TRACE failure-line',num)
        for state in re.findall(r'XCUIApplicationState\(rawValue: (\d+)\)',body):
            print('TRACE application-state',state)
        end=starts[i+1] if i+1<len(starts) else datetime.max
        window=[(t,s) for t,s in events if starts[i]<=t<end]
        for t,label in window:
            print('TRACE os',round((t-starts[i]).total_seconds(),3),label)
        if not any(s in ('test-launch','app-handle') for t,s in window):
            print('TRACE launch-observation-missing')
            useful=False
        if name=='testShareExtension' and result and result[1]=='passed' and not any(s=='selected' for t,s in window):
            print('TRACE selection-observation-missing')
            useful=False
    return useful and names==expected


if __name__=='__main__':
    plan=plans(sys.argv[1],Path('tests/ios/ReferenceApp/ReferenceAppTests.swift').read_text())
    if len(sys.argv)==2:
        print(*plan,sep='\n')
    else:
        sys.exit(0 if report(Path(sys.argv[2]).read_text(errors='replace'),list(stages(sys.stdin)),plan) else 1)
