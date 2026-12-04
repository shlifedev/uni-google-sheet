---
title: 프로필
description: holysheet.json을 고치지 않고, 체크아웃마다 다른 스프레드시트를 읽게 하는 방법입니다.
sidebar:
  order: 3.1
---

프로필은 이름을 붙인 설정 묶음입니다. Addressables의 프로필이 변수마다 값을 가지는 것과 같습니다. 프로필을 고르면 빌드는 `holysheet.json`의 맨 위 설정 대신 그 프로필의 설정을 읽습니다. 같은 저장소를 두 곳에 체크아웃하면(예: `git worktree`) 두 체크아웃은 `holysheet.json` 하나를 같이 씁니다. 그래도 체크아웃마다 다른 프로필을 고를 수 있으므로, 서로 다른 스프레드시트를 읽고 서로 다른 폴더에 쓸 수 있습니다.

## 프로필이 담는 설정

- `holysheet.json`의 맨 위가 `Default` 프로필입니다. 다른 프로필에는 `Default`라는 이름을 쓸 수 없습니다(대소문자 구분 없음).
- 프로필은 맨 위와 같은 섹션 이름(`sources`, `output`, `codegen`, `sheet`, `csv`, `signing`, `build`)을 원하는 만큼 가집니다.
- `inherits`가 없는 기존 프로필은 가진 섹션을 **통째로** 교체합니다. 상속 프로필은 [필드별 오버라이드](#다른-프로필-상속하기)를 사용합니다.
- 프로필이 가지지 않은 섹션은 맨 위 값을 그대로 읽습니다.
- 저장해도 아무도 고치지 않은 프로필에는 섹션이 늘지 않습니다.

예를 들어 `Dev` 프로필이 소스와 출력 폴더를 바꾸고, 나머지는 맨 위를 따르게 하려면 이렇게 적습니다.

```jsonc title="holysheet.json"
{
  "sources": [ { "type": "csv", "path": "Sheets/Live" } ],
  "output":  { "code": "Assets/Game/Tables", "data": "Assets/StreamingAssets/Tables", "schema": false },
  "codegen": { "namespace": "Game.Data" },
  "profiles": {
    "Dev": {
      "sources": [ { "type": "csv", "path": "Sheets/Dev" } ],
      "output":  { "code": "Assets/Dev/Tables", "data": "Assets/StreamingAssets/DevTables" }
    }
  }
}
```

`Dev`를 고르고 빌드하면 `Sheets/Dev`를 읽어 `Assets/Dev/Tables`와 `Assets/StreamingAssets/DevTables`에 쓰고, 네임스페이스는 맨 위의 `Game.Data`를 씁니다. `Dev`의 `output`에는 `schema`가 없으므로 `schema`는 맨 위의 `false`가 아니라 기본값 `true`입니다. 맨 위 `Assets/Game/Tables`와 `Assets/StreamingAssets/Tables`는 건드리지 않습니다.

## 다른 프로필 상속하기

1. 설정 페이지 왼쪽에서 부모로 쓸 프로필을 고릅니다.
2. **+** 메뉴에서 **상속 · 공유** 또는 **상속 · 이 폴더만**을 고릅니다.
3. 새 프로필의 이름을 적습니다.
4. 바꿀 필드 옆의 **오버라이드**를 켜고 값을 수정합니다.
5. 빌드에 적용하려면 **이 프로필 사용**을 누릅니다.

체크하지 않은 필드는 부모 값을 읽기 전용으로 보여 줍니다. 부모를 수정하면 자식에도 반영됩니다. 체크를 켠 필드는 현재 값이 부모와 같아도 자식에 고정됩니다. 체크를 끄면 저장한 오버라이드가 없어지고 부모 값을 다시 따릅니다.

프로필은 부모 하나를 가지며 여러 단계로 상속할 수 있습니다. 왼쪽 트리는 Default 아래에 부모와 자식을 표시합니다. 화살표로 가지를 접거나 펼칠 수 있습니다.

**상속할 프로필**에서 부모를 바꿀 수 있습니다. 기존 독립 프로필에 부모를 지정하면 현재 적용값을 보존하도록 차이를 기록합니다. 이미 상속 중인 프로필의 부모를 바꾸면 직접 지정한 오버라이드는 유지하고 나머지는 새 부모를 따릅니다. **독립 프로필 (기존 방식)**을 고르면 현재 적용 설정을 저장하고 상속을 해제합니다.

공유 프로필은 Default 또는 다른 공유 프로필을 상속합니다. 로컬 프로필은 공유·로컬 프로필 모두 상속할 수 있습니다. 같은 이름이 두 저장 위치에 있어도 부모의 저장 위치까지 기록하므로 참조가 바뀌지 않습니다. 실행 프로필 선택은 기존처럼 로컬 프로필이 우선입니다.

부모 이름을 바꾸면 자식의 참조도 갱신됩니다. 자식이 있는 부모는 삭제할 수 없습니다. 먼저 자식의 부모를 바꾸거나 상속을 해제합니다. 순환 상속과 없는 부모는 오류로 표시합니다.

### 소스 필드 오버라이드

스프레드시트 ID만 바꾸고 인증·스냅샷 설정은 부모를 따르게 할 수 있습니다. 소스 필드의 오버라이드를 처음 켜면 원본 소스에 고정 `id`가 자동으로 저장됩니다. 로컬 자식이 공유 소스를 상속한 경우에는 공유 설정에도 이 ID가 추가됩니다. 부모 목록의 순서가 바뀌어도 같은 소스를 가리킵니다.

소스를 추가하거나 삭제하려면 **소스 목록 전체**의 **오버라이드**를 켭니다. 현재 적용된 목록이 자식에 복사되고, 이후에는 부모의 소스 목록 변경을 따르지 않습니다. 체크를 끄면 자식 목록을 버리고 부모 목록을 다시 사용합니다. 이전의 개별 소스 오버라이드는 복원되지 않습니다.

인증 종류를 그대로 두면 내부 필드를 개별적으로 상속합니다. 인증 종류를 바꾸면 새 종류의 인증 설정으로 교체합니다. 부모에서 오버라이드 대상 소스를 삭제하면 오류가 표시됩니다.

다음 예에서 QA는 Dev의 출력 폴더와 Default의 인증 설정을 읽고, 스프레드시트 ID만 바꿉니다. `id`는 소스를 연결하는 고정값이며 `spreadsheetId`와 별개입니다.

```json title="holysheet.json"
{
	"sources": [
		{
			"id": "tables",
			"type": "google",
			"spreadsheetId": "ORIGINAL_ID",
			"auth": { "type": "apiKey", "apiKeyEnv": "GOOGLE_API_KEY" }
		}
	],
	"profiles": {
		"Dev": {
			"inherits": { "scope": "default" },
			"output": { "data": "Assets/StreamingAssets/DevTables" }
		},
		"QA": {
			"inherits": { "scope": "shared", "name": "Dev" },
			"sourceOverrides": {
				"tables": { "spreadsheetId": "QA_COPY_ID" }
			}
		}
	}
}
```

`sources`와 `sourceOverrides`는 한 프로필에 함께 지정할 수 없습니다. 상속 설정은 Unity, 데스크톱, CLI에서 같은 방식으로 해석됩니다.

## 이런 때 씁니다

- **원본은 두고 사본에서 실험할 때.** 두 번째 체크아웃이 스프레드시트의 사본을 읽게 합니다. 실험이 끝나면 [Google 시트로 되돌려 쓰기](../push/#두-체크아웃으로-실험하고-원본에-반영하기)로 원본에 반영합니다.
- **팀이 개발용 시트와 실제 시트를 나눠 쓸 때.** `holysheet.json`에 프로필을 적고 기본으로 읽을 프로필을 정합니다. [팀이 함께 쓰는 프로필](#팀이-함께-쓰는-프로필)

## 사본을 프로필로 연결하기

원본 스프레드시트 `ORIGINAL_ID`를 읽는 프로젝트에서, 사본 `COPY_ID`를 읽는 프로필 `exp`를 만드는 예입니다.

1. Google Drive에서 원본을 열고 **파일 → 사본 만들기**로 사본을 만듭니다.
2. 사본의 **공유**에서 서비스 계정의 이메일 주소를 추가합니다. 읽기만 하려면 **뷰어**로, 사본에 push도 하려면 **편집자**로 추가합니다.
3. 사본을 로컬 프로필로 추가하고, 이 체크아웃에서 그 프로필을 고릅니다.

   ```bash
   holysheet profile add exp --spreadsheet COPY_ID
   holysheet profile use exp
   ```

4. 빌드합니다. 첫 줄에 지금 읽는 프로필이 표시됩니다.

   ```text
   $ holysheet build
   profile: exp (local)
   ```

`--spreadsheet`와 `--folder`에는 id 대신 URL을 통째로 붙여넣어도 됩니다.

:::note
서비스 계정은 개인 Drive에 있는 스프레드시트를 복사할 수 없습니다. Google이 `Service Accounts do not have storage quota`라고 답합니다. 사본은 사람이 Drive에서 만들거나 다른 도구로 만들고, `holysheet profile add`로 연결합니다.
:::

Drive 폴더 소스라면 폴더 안의 파일을 새 폴더에 복사하고 `--folder <새 폴더의 id>`로 추가합니다. 복사한 파일의 이름은 원본과 같게 맞춥니다. 스냅샷은 워크북마다 파일 이름으로 폴더를 만들기 때문입니다.

## 명령

| 명령 | 하는 일 |
| --- | --- |
| `holysheet profile` | 프로필 목록을 보여 줍니다. [지금 읽는 프로필 확인하기](#지금-읽는-프로필-확인하기) |
| `holysheet profile use <이름>` | 이 체크아웃에서 그 프로필을 읽습니다. |
| `holysheet profile use --none` | 이 체크아웃에서 맨 위 설정을 읽습니다. `holysheet.json`에 기본 프로필이 있어도 마찬가지입니다. |
| `holysheet profile add <이름> --spreadsheet <id 또는 URL>` | 로컬 프로필을 만듭니다. 지금 읽는 소스를 복사하고 `google` 소스의 `spreadsheetId`만 바꿉니다. |
| `holysheet profile add <이름> --folder <id 또는 URL>` | 로컬 프로필을 만듭니다. 지금 읽는 소스를 복사하고 `googleFolder` 소스의 `folderId`만 바꿉니다. |
| `holysheet profile remove <이름>` | 로컬 프로필을 지웁니다. 이 체크아웃이 고른 프로필이었다면 선택도 함께 지워집니다. |

`profile add`에 대해 알아 둘 점입니다.

- 지금 읽는 소스는 고른 프로필이 있으면 그 프로필의 소스이고, 없으면 맨 위 `sources`입니다. 다른 프로필에서 시작하려면 `--profile <이름>`을 붙입니다.
- `auth`, `snapshot`, `sheets` 같은 나머지 항목은 그대로 복사됩니다.
- 만든 프로필에는 `sources`만 들어 있습니다. `output`을 비롯한 나머지 설정은 맨 위를 따릅니다.
- 바꿀 종류의 소스가 정확히 하나일 때만 만듭니다. 없거나 여럿이면 다음처럼 멈춥니다. 이때는 `holysheet.json`에 프로필을 직접 적습니다.

  ```text wrap
  The active sources have 2 googleFolder sources, so it is unclear which id to replace. Add the profile by editing holysheet.json.
  ```

- 만든 프로필을 바로 고르지는 않습니다. 이어서 `holysheet profile use <이름>`을 실행합니다.

`profile remove`는 로컬 프로필만 지웁니다. `holysheet.json`에 있는 프로필은 그 파일을 직접 고쳐서 지웁니다.

## 어떤 프로필을 읽는지

빌드는 아래 표의 위에서부터 보고, 처음으로 정해진 것을 따릅니다.

| 순서 | 정하는 곳 | 예 |
| --- | --- | --- |
| 1 | `--profile <이름>` 옵션 | `holysheet build --profile exp` |
| 2 | 환경 변수 `HOLYSHEET_PROFILE` | `HOLYSHEET_PROFILE=exp holysheet build` |
| 3 | 이 체크아웃의 `.holysheet/local/profiles.json` | `holysheet profile use exp`가 적습니다. |
| 4 | `holysheet.json`의 `profile` | 팀의 기본 프로필 |
| 5 | 정한 곳이 없음 | 맨 위 설정을 읽습니다. |

- 이름은 로컬 프로필에서 먼저 찾고, 없으면 `holysheet.json`의 프로필에서 찾습니다. 같은 이름이 양쪽에 있으면 로컬 프로필을 읽습니다.
- 없는 이름이면 빌드하지 않고 있는 이름을 알려 줍니다.

  ```text wrap
  error: The profile 'exp' does not exist. Available profiles: Dev. Pick one with --profile <name>, or run 'holysheet profile use <name>'.
  ```

- HolySheet 창과 데스크톱 앱에는 `--profile`이 없으므로 2번부터 따릅니다. 설정을 읽었다면 페이지 탭 바로 옆의 **프로필: 이름** 메뉴가 지금 읽는 프로필을 보여 줍니다(맨 위 설정이면 **프로필: 기본**). `HOLYSHEET_PROFILE`이 프로필을 정하면 메뉴에서 고를 수 없습니다.

- 읽을 수 없는 섹션(없는 소스 종류, 모양이 틀린 섹션)이 있는 프로필을 고르면 그 프로필의 이름을 알리며 멈춥니다. 프로필을 고르지 않은 실행도 소스가 없는 프로필처럼 오류로 알리고, 다른 프로필을 고른 실행은 영향을 받지 않습니다.

  ```text wrap
  error: The profile 'exp' cannot be read: source type "nonsense" is not one of "xlsx", "csv", "google", "googleFolder" Fix the profile's sections in holysheet.json or .holysheet/local/profiles.json, or remove the profile.
  ```

- `holysheet build --only`는 다시 읽지 않는 시트를 마지막 빌드에서 가져옵니다. 그래서 다른 프로필로 빌드한 직후에는 `The last build on this machine used a different profile.`라고 멈춥니다. 전체 빌드를 한 번 한 뒤에 부분 빌드를 합니다.

## 지금 읽는 프로필 확인하기

`holysheet profile`은 프로필 목록을 보여 줍니다. 지금 읽는 프로필에는 `*`와 그 프로필을 정한 곳이 붙습니다.

```text
$ holysheet profile
  Dev  (config)
* exp  (local)  selected by local file
```

`local`은 이 체크아웃의 로컬 프로필, `config`는 `holysheet.json`의 프로필입니다. 고른 프로필이 없으면 `No profile is active. Builds read the top-level sources.`라고 표시합니다.

`build`, `check`, `watch`, `push`도 첫 줄에 `profile: exp (local)`처럼 지금 읽는 프로필을 출력합니다. `--json`을 붙이면 결과에 `profile` 항목이 들어갑니다.

## 팀이 함께 쓰는 프로필

`holysheet.json`에 적은 프로필은 저장소를 받은 모든 사람이 고를 수 있습니다. 프로필의 `sources`는 소스 목록 전체를 대신하므로 `auth`와 `snapshot`도 다시 적습니다.

```jsonc title="holysheet.json"
{
  "sources": [
    {
      "type": "googleFolder",
      "folderId": "1Live…",
      "auth": { "type": "apiKey", "apiKeyEnv": "GOOGLE_API_KEY" },
      "snapshot": "Snapshots/Tables"
    }
  ],
  "profile": "Dev",
  "profiles": {
    "Dev": {
      "sources": [
        {
          "type": "googleFolder",
          "folderId": "1Dev…",
          "auth": { "type": "apiKey", "apiKeyEnv": "GOOGLE_API_KEY" },
          "snapshot": "Snapshots/Tables"
        }
      ]
    }
  }
}
```

이 설정에서 아무 프로필도 고르지 않은 체크아웃은 기본 프로필 `Dev`를 읽습니다. 맨 위 `sources`의 실제 시트를 읽으려면 `holysheet profile use --none`을 실행합니다.

- 프로필 이름에는 글자, 숫자, `-`, `_`, `.`만 씁니다. `Default`는 맨 위 설정의 이름이라 쓸 수 없습니다.
- 프로필이 읽는 설정에 소스가 하나 이상 있어야 합니다. `sources`를 적지 않으면 맨 위 `sources`를 읽고, `"sources": []`이면 소스가 없어 빌드가 멈춥니다.
- 설정 페이지에서 프로필을 만들고 고치고 지울 수 있습니다. 직접 `holysheet.json`을 고쳐도 됩니다. **기본**의 설정을 저장해도 `profile`과 `profiles`는 그대로 남습니다.

## 창과 앱에서 프로필 다루기

터미널 없이 HolySheet 창과 데스크톱 앱에서 프로필을 만들고, 고치고, 이름을 바꾸고, 고르고, 지울 수 있습니다. 두 곳의 화면과 글자는 같고, Addressables의 Profiles 창에서 왼쪽 목록의 프로필을 고르면 오른쪽에 그 프로필의 변수가 보이는 것처럼, 설정 페이지에서 프로필을 고르면 그 프로필의 설정 전체가 보입니다.

- **고르기**는 페이지 탭 바로 옆의 **프로필: 이름** 메뉴에서 합니다. **기본**은 맨 위 설정을 읽습니다. 고르면 선택이 `.holysheet/local/profiles.json`에 저장되고, 창이나 앱이 Reload와 똑같이 다시 읽고, 설정 페이지에서도 그 프로필이 선택됩니다. **프로필 관리…**는 설정 페이지를 엽니다.
- 설정 페이지의 **왼쪽**은 상속 관계를 보여 주는 트리입니다. **기본**이 맨 위이고 같은 부모 아래의 프로필은 이름순입니다. 이 폴더만 쓰는 프로필에는 **이 폴더만**, 지금 읽는 프로필에는 **사용 중** 표시가 붙습니다. 행을 누르면 오른쪽에 그 프로필이 보일 뿐, 빌드가 읽는 프로필은 바뀌지 않습니다. 설정 페이지는 지금 읽는 프로필을 고른 채로 열립니다.
- **오른쪽 위**에서 프로필 이름을 고치고(Enter를 누르거나 입력칸을 벗어나면 바뀝니다), **이 프로필 사용**으로 빌드가 읽을 프로필을 바꾸고(왼쪽 목록에서 프로필을 더블클릭해도 같습니다), **지우기**로 지웁니다. 지울 때는 먼저 확인을 묻고, 지운 뒤에는 지금 읽는 프로필이 선택됩니다. **기본**은 이름을 바꾸거나 지울 수 없습니다.
- 그 아래의 **소스**, **출력**, **시트와 빌드 옵션**, **서명**은 고른 프로필의 설정 전체입니다. 기존 독립 프로필을 고치면 모든 섹션이 저장됩니다. 상속 프로필은 지정한 오버라이드만 저장합니다. **서명**의 키 만들기와 검증도 선택한 프로필에 적용됩니다. 프로필의 키 파일 이름은 `holysheet.<이름>.private.key`입니다. 가장 아래의 **에디터**(Unity) 또는 **앱**(데스크톱)은 프로필에 속하지 않아 선택과 상관없이 같습니다.
- 목록 위의 **+**에서 **복제** 또는 **상속**을 고르고 **공유** 또는 **이 폴더만** 저장 위치를 선택합니다. 그러면 `Profile1`처럼 비어 있는 첫 이름으로 만들고 이름 입력칸을 바로 열어 진짜 이름을 적게 합니다. **공유**는 `holysheet.json`에 저장되어 프로젝트를 받는 모두에게 생기고, **이 폴더만**은 `.holysheet/local/profiles.json`에 저장됩니다.

창과 앱에서 아직 못 하는 일은 `holysheet.json`의 기본 프로필(`profile`) 고르기와 push입니다. 이 일은 명령줄이나 `holysheet.json`에서 합니다.

## 체크아웃마다 따로 두는 파일

`holysheet profile use`, `add`, `remove`와, 창과 앱에서 프로필을 고르거나 이 폴더만 쓰는 프로필을 만들고 고치고 지우는 일은 `.holysheet/local/profiles.json`을 고칩니다. 이 폴더에는 `*` 한 줄만 적힌 `.gitignore`가 함께 생기므로 git에 올라가지 않습니다. 그래서 체크아웃마다 다른 프로필을 고를 수 있습니다.

```jsonc title=".holysheet/local/profiles.json"
{
  "profile": "exp",
  "profiles": {
    "exp": {
      "sources": [
        { "type": "google", "spreadsheetId": "COPY_ID", … }
      ]
    }
  }
}
```

`profile`이 `""`이면 맨 위 `sources`를 읽습니다. `holysheet profile use --none`이 이렇게 적습니다. 같은 폴더의 `base/`에는 [push](../push/#push가-비교하는-세-가지)가 쓰는 마지막 동기화 기록이 있습니다.

`git worktree add`로 만든 새 체크아웃에는 이 폴더가 없습니다. 키 파일처럼 git에 올리지 않은 파일도 없으므로, 필요한 파일은 새 체크아웃에 복사합니다.
