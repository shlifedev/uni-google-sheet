---
title: holysheet.json 레퍼런스
description: 설정 파일의 모든 항목과 기본값, 설정 페이지에서의 이름입니다.
sidebar:
  order: 1
---

`holysheet.json`은 프로젝트 폴더(Unity에서는 `Assets`와 나란한 위치)에 있는 설정 파일입니다. Unity 창, 데스크톱 앱, 명령줄 도구가 모두 이 파일을 읽습니다. 보통은 **설정** 페이지에서 고치지만, 직접 고쳐도 됩니다.

파일 안의 경로는 모두 `holysheet.json`이 있는 폴더를 기준으로 합니다.

## 전체 예

```jsonc title="holysheet.json"
{
  "sources": [
    { "type": "xlsx", "path": "Sheets" },
    { "type": "csv", "path": "Sheets/Csv" },
    {
      "type": "google",
      "spreadsheetId": "1AbC…",
      "auth": { "type": "serviceAccount", "keyFile": "secrets/sa.json" },
      "snapshot": "Snapshots/Balance"
    },
    {
      "type": "googleFolder",
      "folderId": "1XyZ…",
      "auth": { "type": "apiKey", "apiKeyEnv": "GOOGLE_API_KEY" }
    }
  ],
  "output": {
    "code": "Assets/Game/Generated/Tables",
    "data": "Assets/StreamingAssets/Tables",
    "csv": null,
    "schema": true
  },
  "codegen": {
    "namespace": "Game.Data",
    "tablesClass": "GameTables",
    "serializer": "memorypack"
  },
  "sheet": {
    "header": ["type", "name", "comment"],
    "arraySeparator": ","
  },
  "csv": { "backend": "auto" },
  "signing": {
    "publicKey": "rsa:…",
    "privateKeyFile": "holysheet.private.key"
  },
  "build": { "label": null, "parallel": true }
}
```

`sources`만 있으면 나머지는 기본값을 씁니다.

## sources

시트를 읽어 올 곳의 목록입니다. 설정 페이지의 **소스**에 해당합니다. [소스 연결하기](../../tools/sources/)

| 항목 | 쓰는 종류 | 설명 |
| --- | --- | --- |
| `id` | 모두 | 상속 오버라이드에서 소스를 연결하는 선택적 고정 ID. 소스 목록 안에서 중복될 수 없습니다. UI가 필요할 때 자동 생성합니다. |
| `type` | 모두 | `xlsx`, `csv`, `google`, `googleFolder` 중 하나 |
| `path` | `xlsx`, `csv` | 파일 또는 폴더의 경로 |
| `spreadsheetId` | `google` | 스프레드시트 URL의 `/d/` 뒤에 있는 id |
| `folderId` | `googleFolder` | Drive 폴더 URL의 `/folders/` 뒤에 있는 id |
| `auth` | `google`, `googleFolder` | 접근 방식. 아래 표를 보세요. |
| `sheets` | `google` | 읽을 탭의 목록. `[{ "name": "Item", "gid": 0 }]`. 없으면 모든 탭을 읽습니다. |
| `snapshot` | `google`, `googleFolder` | 읽어 온 시트를 CSV로 저장할 폴더 |
| `name` | `google`, `googleFolder` | 메시지와 목록에 표시할 이름. 없으면 문서의 제목을 쓰고, 제목을 알 수 없으면 id를 씁니다. |

### auth

| `type` | 설정 페이지 | 함께 적는 항목 |
| --- | --- | --- |
| `public` | 공개 링크 | 없음 |
| `apiKey` | API 키 | `apiKeyEnv`(키가 든 환경 변수의 이름) 또는 `apiKey`(키 자체) |
| `serviceAccount` | 서비스 계정 | `keyFile`(JSON 키 파일의 경로) |
| `accessToken` | 액세스 토큰 | `accessTokenEnv`(토큰이 든 환경 변수의 이름) |
| `command` | 명령 실행 | `command`(자격 증명을 출력하는 명령) |
| `oauth` | 구글 계정 | `oauthClient`(Desktop OAuth 클라이언트 JSON) 또는 `oauthClientFile`(그 파일의 경로), `oauthWriteAccess`(push용 쓰기 권한 요청). 로그인은 소스 카드의 **구글 로그인**에서 하고, 토큰은 이 컴퓨터의 보안 저장소에 둡니다. |
| `custom` | 커스텀 프로바이더 | `provider`(C# 클래스의 이름). Unity 에디터 전용 |

`apiKey`에 키를 직접 적으면 `holysheet.json`에 그대로 저장되어 저장소에 올라갑니다. `apiKeyEnv`를 권합니다.

## profile, profiles

이름을 붙인 설정 묶음입니다. 프로필 하나가 `sources`, `output`, `codegen`, `sheet`, `csv`, `signing`, `build` 중 원하는 섹션을 담습니다. [프로필](../../tools/profiles/)

| 항목 | 기본값 | 설명 |
| --- | --- | --- |
| `profile` | 없음 | 기본으로 읽을 프로필의 이름. 없으면 맨 위 설정을 읽습니다. |
| `profiles` | 없음 | 프로필 이름마다 한 객체. 객체의 키는 맨 위와 같은 섹션 이름이고, 값은 그 섹션과 같은 모양입니다. |

```jsonc
"profile": "Dev",
"profiles": {
  "Dev": {
    "sources": [ { "type": "googleFolder", … } ],
    "output":  { "code": "Assets/Dev/Tables", "data": "Assets/StreamingAssets/DevTables" }
  }
}
```

- `inherits`가 없는 프로필이 가진 섹션은 맨 위의 같은 섹션을 통째로 대신합니다. 항목 하나씩 합치지 않습니다. 위 예의 `output`에는 `schema`가 없으므로 `schema`는 맨 위 값이 아니라 기본값(`true`)입니다. `sources`도 마찬가지여서 `auth`와 `snapshot`을 프로필 안에 다시 적습니다.
- 프로필이 적지 않은 섹션은 맨 위 값을 그대로 읽습니다. `sources`만 적은 프로필은 맨 위 `output`을 따릅니다.
- 맨 위 설정은 `Default` 프로필입니다. 다른 프로필에 `Default`라는 이름은 쓸 수 없습니다(대소문자 구분 없음).
- 프로필 이름에는 글자, 숫자, `-`, `_`, `.`만 씁니다.
- 프로필이 읽는 설정에 소스가 하나 이상 있어야 합니다. `sources`를 적지 않으면 맨 위 `sources`를 읽고, `"sources": []`이면 소스가 없어 빌드가 멈춥니다.
- 읽을 수 없는 섹션(없는 소스 종류, 모양이 틀린 섹션)이 있는 프로필을 고르면 프로필 이름을 알리며 멈춥니다. 프로필을 고르지 않은 실행도 소스가 없는 프로필처럼 오류로 알리고, 다른 프로필을 고른 실행은 영향을 받지 않습니다.
- `--profile` 옵션, 환경 변수 `HOLYSHEET_PROFILE`, 로컬 프로필 파일이 `profile`보다 먼저입니다. [어떤 프로필을 읽는지](../../tools/profiles/#어떤-프로필을-읽는지)

### inherits, sourceOverrides

`inherits`가 있는 프로필은 부모의 최종 설정에 직접 지정한 필드만 병합합니다. `inherits`가 없는 기존 프로필의 동작은 유지됩니다.

| 항목 | 값 | 설명 |
| --- | --- | --- |
| `inherits` | `{ "scope": "default" }` | 맨 위 설정 상속 |
| `inherits` | `{ "scope": "shared", "name": "Dev" }` | `holysheet.json`에 정의된 Dev 상속 |
| `inherits` | `{ "scope": "local", "name": "Mine" }` | 로컬 프로필 상속. 자식도 로컬이어야 함 |
| `sourceOverrides` | `{ "소스 ID": { "spreadsheetId": "COPY_ID" } }` | 부모 소스에서 지정한 필드만 변경 |

- 필드 누락은 상속입니다. 명시적 `null`은 부모 값을 비우며, 해당 설정 파서의 기본값을 적용합니다.
- `false`, 빈 문자열, 빈 배열도 명시적으로 지정한 값입니다. 배열은 전체 교체합니다.
- `sources`는 목록 전체를 교체합니다. `sourceOverrides`와 동시에 지정할 수 없습니다.
- `sourceOverrides`에서는 소스의 `id`와 `type`을 변경할 수 없습니다. 인증 종류(`auth.type`)를 바꾸면 인증 객체를 교체합니다.
- 부모는 하나이며 다단계 상속을 지원합니다. 순환·없는 부모·없는 소스 ID는 오류입니다.
- 공유 프로필은 로컬 프로필을 부모로 지정할 수 없습니다. 같은 이름이 있어도 `scope`가 부모의 저장 위치를 고정합니다.

[상속 프로필 만들기와 설정 예](../../tools/profiles/#다른-프로필-상속하기)

### 로컬 프로필 파일

`.holysheet/local/profiles.json`은 체크아웃마다 따로 두는 파일입니다. `holysheet profile use`, `add`, `remove`가 이 파일을 고칩니다. 폴더에 `*` 한 줄짜리 `.gitignore`가 함께 생기므로 git에 올라가지 않습니다.

| 항목 | 설명 |
| --- | --- |
| `profile` | 이 체크아웃이 고른 프로필의 이름. `""`이면 `holysheet.json`의 `profile`이 있어도 맨 위 `sources`를 읽습니다. |
| `profiles` | 이 체크아웃에만 있는 프로필. 모양은 `holysheet.json`의 `profiles`와 같고, 같은 이름이면 이쪽을 읽습니다. |

## output

결과를 쓸 곳입니다. 설정 페이지의 **출력**에 해당합니다.

| 항목 | 설정 페이지 | 기본값 | 설명 |
| --- | --- | --- | --- |
| `code` | 코드 | `Generated/Code` | `.g.cs` 파일을 쓸 폴더. Unity에서는 `Assets` 아래여야 컴파일됩니다. |
| `data` | 데이터 | `Generated/Data` | `.bytes` 파일과 매니페스트를 쓸 폴더 |
| `csv` | 변환된 CSV | 없음 | 지정하면 시트 규칙을 적용한 뒤의 테이블을 CSV로도 씁니다. |
| `schema` | 스키마 파일 쓰기 | `true` | 데이터 옆에 `tables.schema.json`을 씁니다. 생성된 코드 없이 열 구성을 알아야 하는 도구를 위한 파일입니다. |

Unity에서 **holysheet.json 만들기**로 만들면 `code`는 `Assets/Game/Generated/Tables`, `data`는 `Assets/StreamingAssets/Tables`로 설정됩니다.

## codegen

생성되는 코드에 관한 설정입니다. 설정 페이지의 **출력** 아래쪽에 있습니다.

| 항목 | 설정 페이지 | 기본값 | 설명 |
| --- | --- | --- | --- |
| `namespace` | 네임스페이스 | `Game.Data` | 생성된 클래스의 네임스페이스 |
| `tablesClass` | 테이블 클래스 | `GameTables` | 모든 테이블을 담는 클래스의 이름 |
| `serializer` | 직렬화 | `memorypack` | `memorypack` 또는 `messagepack` |

## sheet, csv, build

설정 페이지의 **시트와 빌드 옵션**에 해당합니다.

| 항목 | 설정 페이지 | 기본값 | 설명 |
| --- | --- | --- | --- |
| `sheet.header` | 헤더 행 | `["type", "name", "comment"]` | 헤더 행의 구성. [헤더 행 바꾸기](../../sheets/basics/#헤더-행-바꾸기) |
| `sheet.arraySeparator` | 배열 구분자 | `,` | 배열 값을 나누는 글자 하나 |
| `csv.backend` | CSV 리더 | `auto` | CSV를 읽는 방식. `auto`, `builtin`, `sep`. 결과는 모두 같습니다. |
| `build.parallel` | 병렬 처리 | `true` | 여러 스레드로 빌드합니다. 결과는 같습니다. |
| `build.label` | 빌드 라벨 | 없음 | 매니페스트에 남길 버전 표시 |
| `build.cache` | (없음) | `.holysheet/cache` | [선택 빌드](../../tools/partial-build/)가 쓰는 캐시 폴더 |
| `build.validators` | (없음) | `[]` | [프로젝트 검증기](../../tools/problems/#데스크톱과-cli에서도-같은-규칙-쓰기)가 들어 있는 DLL 경로 목록. 설정 파일 기준입니다. |

## signing

설정 페이지의 **서명 (…)** 묶음에 해당합니다. [변조 감지와 서명](../../runtime/integrity/#서명)

| 항목 | 설정 페이지 | 설명 |
| --- | --- | --- |
| `publicKey` | 공개 키 | 값이 있으면 빌드할 때 서명하고, 게임은 서명된 데이터만 불러옵니다. |
| `privateKeyFile` | 개인 키 파일 | 개인 키 파일의 경로. 저장소에 올리지 않습니다. |
| `privateKeyEnv` | 개인 키 환경 변수 | 개인 키의 내용이 든 환경 변수의 이름. CI에서 씁니다. 파일보다 먼저 씁니다. |

## 파일에 저장되지 않는 설정

창의 언어, **보기** 메뉴의 표 모양, 데스크톱 앱의 테마는 각자의 컴퓨터에 저장됩니다. Unity에서는 프로젝트의 `UserSettings` 폴더에 저장됩니다.

체크아웃마다 다른 상태는 `.holysheet/local/`에 있고 git에 올라가지 않습니다.

- `profiles.json`: 고른 프로필과 로컬 프로필. [로컬 프로필 파일](#로컬-프로필-파일)
- `base/`: 탭마다 마지막으로 Google과 맞췄을 때의 내용. [push](../../tools/push/#push가-비교하는-세-가지)가 비교에 씁니다.
