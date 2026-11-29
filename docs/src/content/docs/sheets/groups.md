---
title: 열 묶기
description: 함께 다니는 열을 한 묶음으로 만들어, 행마다 통째로 채우거나 통째로 비우게 하는 방법입니다.
sidebar:
  order: 6
---

‘무엇을 몇 개 떨어뜨리는가’처럼 함께 채워야 뜻이 통하는 열이 있습니다. 필드 이름에 점(`.`)을 찍으면 그 열들이 한 묶음이 됩니다. 묶음은 행마다 **전부 채우거나 전부 비웁니다.** 하나만 채운 행은 검사에서 오류로 알려 줍니다.

## 묶음 만들기

필드 이름을 `묶음이름.필드이름`으로 적습니다. 점 앞의 이름이 같은 열이 한 묶음입니다.

<div class="hs-sheet not-content">
<table>
<thead><tr><th></th><th>A</th><th>B</th><th>C</th><th>D</th><th class="hs-note"></th></tr></thead>
<tbody>
<tr class="hs-head"><th>1</th><td>Key&lt;int&gt;</td><td>string</td><td>Ref&lt;Item&gt;</td><td>int</td><td class="hs-note">타입</td></tr>
<tr class="hs-head"><th>2</th><td>Id</td><td>Name</td><td>Drop.Item</td><td>Drop.Count</td><td class="hs-note">C, D열이 묶음 Drop</td></tr>
<tr class="hs-head"><th>3</th><td>몬스터 번호</td><td>이름</td><td>떨어뜨리는 아이템</td><td>개수</td><td class="hs-note">설명</td></tr>
<tr><th>4</th><td>1</td><td>슬라임</td><td></td><td></td><td class="hs-note">묶음 없음</td></tr>
<tr><th>5</th><td>2</td><td>고블린</td><td>2001</td><td>2</td><td class="hs-note">묶음 있음</td></tr>
</tbody>
</table>
<div class="hs-tabs"><span class="hs-on">Monster</span></div>
</div>

| 행의 상태 | 결과 |
| --- | --- |
| 묶음의 칸을 모두 채움 | 묶음이 있습니다. |
| 묶음의 칸을 모두 비움 | 묶음이 없습니다. 코드에서 `null`입니다. |
| 일부만 채움 | 오류입니다. 검사가 빈 칸을 짚어 줍니다. |

```text wrap
error: Game.xlsx / Monster!D6
  'Drop' is filled in on this row, but 'Drop.Count' is empty.
  fix: Fill in every Drop.* cell of the row, or leave them all empty. Only Ref<...>? and array columns of a group may stay empty.
```

묶음이 아닌 열은 빈 칸이 기본값(`0`, `false`, 빈 문자열)이 되지만, 채워진 묶음 안에서는 빈 칸을 허용하지 않습니다. 개수를 빠뜨린 것과 `0`개를 구별하기 위해서입니다. `0`이 맞다면 `0`을 적습니다.

## 비워도 되는 칸

묶음이 채워진 행에서도 다음 두 타입의 칸은 비워 둘 수 있습니다.

| 타입 | 빈 칸의 뜻 |
| --- | --- |
| `Ref<Item>?` | 가리키는 행 없음 |
| 배열(`int[]`, `Ref<Item>[]` 등) | 빈 배열 |

이 칸들도 값을 적으면 묶음을 채운 것으로 봅니다. 예를 들어 `Drop.Bonus`(`Ref<Item>?`)만 적고 `Drop.Item`을 비우면 오류입니다.

## 코드에서 읽기

묶음은 행 클래스 안의 타입이 됩니다. `Monster` 테이블의 묶음 `Drop`은 `MonsterRow.DropFields`이고, 행에서는 `Drop`으로 읽습니다. 묶음이 없는 행에서는 `null`입니다.

```csharp
MonsterRow goblin = tables.Monster.Get(2);

if (goblin.Drop is { } drop)
{
    ItemRow item = tables.Item.Get(drop.Item);
    Debug.Log($"{item.Name} x{drop.Count}");   // 체력 물약 x2
}

MonsterRow slime = tables.Monster.Get(1);
bool drops = slime.Drop.HasValue;              // false
```

묶음 안의 필드는 점 뒤의 이름 그대로입니다. `Drop.Item`은 `drop.Item`, `Drop.Count`는 `drop.Count`입니다.

## 지켜야 할 규칙

- 점은 한 번만 씁니다. `A.B.C`처럼 묶음 안에 묶음을 둘 수 없습니다.
- 묶음 이름과 필드 이름은 [이름 짓기](../basics/#이름-짓기) 규칙을 각각 따릅니다.
- 묶음의 열은 키나 인덱스가 될 수 없습니다. `Key<>`, `Index<>` 열은 점 없는 이름으로 둡니다.
- 묶음 안에서는 같은 필드 이름을 두 번 쓸 수 없습니다. 한 칸에 여러 값을 담으려면 타입을 배열(`int[]`)로 합니다.
- 묶음과 이름이 같은 필드를 함께 둘 수 없습니다. 묶음 `Drop`이 있는 테이블에는 `Drop` 필드와 `DropFields` 필드를 만들 수 없습니다.

묶음의 열은 서로 붙어 있지 않아도 되고, [열을 나눠 적는 시트](../splitting/#열을-나눠-적기)에 있어도 됩니다. [설정 테이블](../splitting/#설정-테이블)에서도 같은 방식으로 씁니다.

## 검증 규칙에서 쓰기

[C# 검증 규칙](../../tools/problems/#c으로-프로젝트-검증-규칙-추가하기)에서는 `row.Has("Drop")`으로 그 행이 묶음을 채웠는지 확인하고, 필드는 `Drop.Count`처럼 점까지 적은 이름으로 읽습니다.

```csharp
foreach (var row in context.Table("Monster").Rows)
{
    if (row.Has("Drop") && row.Get<int>("Drop.Count") <= 0)
    {
        context.Error(row, "Drop.Count", "개수는 1 이상이어야 합니다.");
    }
}
```
