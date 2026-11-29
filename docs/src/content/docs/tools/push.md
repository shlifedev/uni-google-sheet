---
title: Google 시트로 되돌려 쓰기
description: 스냅샷 CSV에서 고친 내용이나 git으로 병합한 내용을 원래 Google 스프레드시트에 쓰는 방법입니다.
sidebar:
  order: 3.2
---

`holysheet push`는 [스냅샷 폴더](../google-sheets/#오프라인으로-빌드하기)의 CSV를, 그 CSV를 읽어 온 Google 스프레드시트에 다시 씁니다. 스냅샷을 직접 고쳤을 때, 또는 다른 체크아웃에서 만든 스냅샷을 git으로 병합했을 때 씁니다. 명령줄 도구에만 있는 명령입니다.

## 준비하기

- Google 소스에 **스냅샷 폴더**가 있어야 합니다. 온라인으로 한 번 빌드해 스냅샷을 만들어 둡니다.
- 쓸 수 있는 자격 증명이 필요합니다. **서비스 계정**을 쓰고, 스프레드시트(또는 그 폴더)의 **공유**에서 서비스 계정의 이메일 주소를 **편집자**로 추가합니다.
- **API 키**와 **공개 링크**로는 쓸 수 없습니다.
- **액세스 토큰**을 쓴다면 토큰에 `drive.readonly`와 `spreadsheets` 범위가 있어야 합니다. push만 이 범위를 요청하고, 읽을 때는 읽기 전용 범위를 씁니다.

## 셀 하나를 고쳐 올리기

제목이 `Quests`인 스프레드시트의 `Quest` 탭을 예로 듭니다. 스냅샷 파일은 `Sheets/Snapshot/Quest.csv`입니다.

**Quest**

| `Key<int>` | `string` | `int` |
| --- | --- | --- |
| Id | Name | Level |
| 퀘스트 번호 | 이름 | 레벨 |
| 1 | 첫걸음 | 1 |
| 2 | 고블린 소탕 | 3 |

스냅샷에서 C5 셀(`고블린 소탕`의 레벨)을 `3`에서 `5`로 고칩니다. 먼저 `--dry-run`으로 무엇을 쓸지 확인합니다.

```text wrap
$ holysheet push --dry-run
  pushed    Quests / Quest  1 cell(s)
dry run: would push 1 cells to 1 tabs (0 new), 0 updated from Google, 0 in sync, 0 warnings. Nothing was written.
```

맞으면 실제로 씁니다.

```text wrap
$ holysheet push
  pushed    Quests / Quest  1 cell(s)
pushed 1 cells to 1 tabs (0 new), 0 updated from Google, 0 in sync, 0 warnings.
```

Google에는 C5 한 칸만 쓰입니다. 다른 셀의 값과 서식은 그대로입니다.

## push가 비교하는 세 가지

push는 탭마다 세 가지를 비교합니다.

| 이름 | 내용 |
| --- | --- |
| 마지막 동기화 | 이 체크아웃이 마지막으로 Google과 맞췄을 때의 탭입니다. 온라인으로 읽을 때와 push할 때마다 `.holysheet/local/base/`에 기록합니다. git에는 올라가지 않습니다. |
| 스냅샷 | 스냅샷 폴더의 CSV 파일 |
| Google | 지금 Google에 있는 탭 |

| 스냅샷 | Google | 결과 |
| --- | --- | --- |
| 마지막 동기화와 같음 | 바뀜 | Google의 내용을 스냅샷에 받습니다. Google에는 쓰지 않습니다(`pulled`). |
| 바뀜 | 마지막 동기화와 같음 | 스냅샷을 Google에 씁니다(`pushed`). |
| 바뀜 | 바뀜, 세 가지의 크기가 같음 | 셀마다 합칩니다. 한쪽만 바뀐 셀은 바뀐 쪽을 따릅니다. 양쪽이 서로 다른 값으로 바꾼 셀은 충돌입니다. |
| 바뀜 | 바뀜, 크기가 다름 | 충돌입니다. 셀끼리 맞출 수 없습니다. |
| 기록 없음 | 스냅샷과 다름 | 충돌입니다. 어느 쪽이 바뀌었는지 알 수 없습니다. |

- 스냅샷과 Google이 같으면 기록과 상관없이 쓸 것이 없습니다(`in sync`).
- 크기는 행 수와 가장 긴 행의 칸 수입니다. 끝에 있는 빈 칸과 빈 행은 세지 않습니다.
- 그래서 한쪽에서 행을 추가하고 다른 쪽에서 아무 셀이나 고쳤다면 충돌입니다.

위 예에서 스냅샷은 C5를 고쳤고, 그사이 누군가 Google에서 B4를 고쳤다면 이렇게 합칩니다.

| 셀 | 마지막 동기화 | 스냅샷 | Google | 결과 |
| --- | --- | --- | --- | --- |
| B4 | 첫걸음 | 첫걸음 | 첫 걸음 | 스냅샷이 `첫 걸음`을 받습니다. |
| C5 | 3 | 5 | 3 | Google에 `5`를 씁니다. |

```text wrap
  pushed    Quests / Quest  1 cell(s)  (kept Google's changes to other cells)
```

push가 끝나면 스냅샷과 마지막 동기화 기록은 합친 결과를 담습니다. 스냅샷 파일이 바뀌었을 수 있으니 다시 커밋합니다.

## 충돌이 있으면 아무것도 쓰지 않습니다

Google에서도 C5를 `4`로 고쳤다면 C5는 충돌입니다. 충돌이나 다른 오류가 하나라도 있으면 push는 첫 번째 쓰기 전에 멈춥니다. 문제가 없는 다른 탭도 쓰지 않습니다.

```text wrap
error: Quests / Quest
  1 cell(s) changed in both the snapshot and Google since the last sync.
  C5: last synced "3", snapshot "5", Google "4"
  fix: Make the cells agree in the snapshot or in Google and push again, or pass --force to let the snapshot win.
  conflict  Quests / Quest
failed: 1 errors, 1 conflicts. Nothing was written to Google.
```

충돌한 셀은 탭마다 20개까지 표시됩니다. 쓰지 않은 다른 탭은 `skipped`로 표시되고 `not pushed because another tab stopped the push`가 붙습니다.

셋 중 하나로 고칩니다.

- 스냅샷이나 Google에서 그 셀을 같은 값으로 맞추고 다시 push합니다.
- 스냅샷의 값이 맞다면 `holysheet push --force`로 덮어씁니다.
- 스냅샷에서 고친 내용을 버리려면 `holysheet build --discard-local`을 실행합니다. 읽은 탭의 스냅샷이 모두 Google의 내용으로 바뀝니다.

충돌 메시지는 세 가지입니다.

| 메시지의 첫 줄 | 뜻 |
| --- | --- |
| `… cell(s) changed in both the snapshot and Google since the last sync.` | 같은 셀을 양쪽에서 서로 다른 값으로 바꿨습니다. |
| `Both the snapshot and Google changed since the last sync, and the tab's size differs, …` | 양쪽이 바뀌었고 행이나 열의 수가 다릅니다. 크기를 맞추거나 `--force`를 씁니다. |
| `No earlier sync of this tab is recorded in this checkout, …` | 이 체크아웃에 그 탭의 기록이 없습니다. 새로 받은 저장소이거나 `.holysheet/local`을 지웠을 때입니다. |

## 옵션

| 옵션 | 하는 일 |
| --- | --- |
| `--dry-run` | 같은 비교를 하고 아무것도 쓰지 않습니다. Google, 스냅샷, 마지막 동기화 기록이 모두 그대로입니다. |
| `--force` | 충돌하면 스냅샷이 이깁니다. 크기가 달라 생긴 충돌이나 기록이 없는 탭은 탭 전체가 스냅샷과 같아집니다. |
| `--profile <이름>` | 그 [프로필](../profiles/)의 소스로 push합니다. |
| `--json` | 결과를 JSON으로 출력합니다. |

## 결과 읽기

탭마다 한 줄씩 표시합니다.

| 표시 | 뜻 |
| --- | --- |
| `pushed` | Google에 셀을 썼습니다. |
| `created` | 스냅샷에만 있는 CSV로 새 탭을 만들고 채웠습니다. |
| `pulled` | Google만 바뀌어서 스냅샷을 Google에 맞췄습니다. |
| `conflict` | 충돌입니다. |
| `skipped` | 건너뛰었습니다. 괄호 안에 이유가 붙습니다. |

스냅샷과 Google이 같은 탭은 목록에 나오지 않고, 마지막 줄의 `in sync` 개수에만 들어갑니다. `--json`에서는 `"status": "in sync"`로 나옵니다. 실패하면 종료 코드 `1`로 끝납니다.

## push가 쓰는 것과 그대로 두는 것

- Google과 다른 셀만 씁니다. 나머지 셀의 값과 서식은 그대로입니다.
- 값은 스냅샷에 적힌 글자 그대로 씁니다(`valueInputOption=RAW`). `007`은 `007`로 남고, `2026-01-31`은 날짜가 아닌 글자로 들어갑니다.
- 스냅샷에만 있는 CSV 파일은 새 탭이 됩니다.
- Google에만 있는 탭은 건드리지 않습니다. `skipped`로 표시되고 `Google has this tab, the snapshot does not; it is left alone`이 붙습니다.
- 스냅샷이 탭보다 크면 탭의 행과 열을 먼저 늘립니다.
- 스냅샷 끝에서 지운 행은 Google에서 빈 셀이 됩니다. 탭의 크기는 그대로입니다.
- Drive 폴더 안의 `.xlsx` 파일은 경고와 함께 건너뜁니다.

## 온라인으로 읽다가 멈출 때

이제 스냅샷에는 Google에 없는 내용이 있을 수 있습니다. 그래서 온라인 빌드, 검사, `watch`는 스냅샷을 덮어쓰기 전에 확인합니다. 스냅샷에 Google에 없는 셀이 있으면 그 셀을 알려 주고, 아무것도 쓰지 않고 멈춥니다.

```text wrap
error: google:ORIGINAL_ID
  Quests / Quest: the snapshot file Quest.csv holds 1 cell(s) that Google does not have.
  C5: snapshot "5", Google "3"
  fix: Run 'holysheet push' to send the snapshot's changes to Google, or pass --discard-local to build, check or watch to take Google's content and drop them.
failed: 1 errors, 0 warnings. Nothing was written.
```

- 고친 내용을 Google에 보내려면 `holysheet push`를 실행한 뒤 다시 빌드합니다.
- 고친 내용을 버리려면 `holysheet build --discard-local`을 실행합니다. `check`와 `watch`에도 붙일 수 있습니다.

다음 경우에는 멈추지 않고 전처럼 스냅샷을 덮어씁니다.

- 스냅샷은 그대로이고 Google만 바뀌었을 때
- 이 체크아웃에 그 탭의 마지막 동기화 기록이 없을 때

HolySheet 창과 데스크톱 앱에는 push와 `--discard-local`이 없습니다. 창에서 이 오류가 나면 터미널에서 위 명령을 실행합니다.

## 두 체크아웃으로 실험하고 원본에 반영하기

원본 스프레드시트는 그대로 두고 두 번째 체크아웃에서 사본으로 실험한 뒤, 결과를 원본에 반영하는 순서입니다. 첫 번째 체크아웃 `game`은 다음 소스를 읽고 스냅샷을 커밋합니다.

```jsonc title="holysheet.json"
"sources": [
  {
    "type": "google",
    "spreadsheetId": "ORIGINAL_ID",
    "auth": {
      "type": "serviceAccount",
      "keyFile": "secrets/sa.json"
    },
    "snapshot": "Sheets/Snapshot"
  }
]
```

1. `game`에서 온라인으로 빌드합니다. 스냅샷과 이 체크아웃의 마지막 동기화 기록이 생깁니다. 스냅샷을 커밋하고 두 번째 체크아웃을 만듭니다.

   ```bash
   holysheet build
   git add Sheets/Snapshot && git commit -m "Snapshot"
   git worktree add ../game-exp -b exp
   ```

2. Google Drive에서 원본의 사본을 만들고, 사본을 서비스 계정에 **편집자**로 공유합니다. `git worktree`는 git에 올라간 파일만 체크아웃하므로 `secrets/sa.json`을 `../game-exp`에도 복사합니다.

3. `game-exp`에서 사본을 로컬 프로필로 연결하고 빌드합니다. Google에서 사본을 고치고 다시 빌드한 뒤 스냅샷을 커밋합니다.

   ```bash
   cd ../game-exp
   holysheet profile add exp --spreadsheet COPY_ID
   holysheet profile use exp
   holysheet build       # profile: exp (local)
   git add Sheets/Snapshot && git commit -m "Experiment"
   ```

4. `game`에서 병합하고 push합니다. `game`은 프로필을 고르지 않았으므로 `ORIGINAL_ID`에 씁니다. 병합한 스냅샷을 1번의 마지막 동기화 기록, 그리고 지금의 원본과 비교합니다.

   ```bash
   cd ../game
   git merge exp
   holysheet push --dry-run
   holysheet push
   ```

병합한 뒤 push하기 전에 `game`에서 `holysheet build`를 실행하면 [온라인으로 읽다가 멈출 때](#온라인으로-읽다가-멈출-때)의 오류로 멈춥니다. 병합이 잘못된 것이 아닙니다. push를 먼저 실행합니다.

`googleFolder` 소스는 소스에 설정한 Drive 폴더를 읽어 그 안의 스프레드시트에 씁니다. 스프레드시트는 파일 이름으로 스냅샷 폴더와 짝을 짓고, 병합으로 들어온 `workbooks.index`는 push의 대상을 바꾸지 않습니다.
