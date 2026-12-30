# 事前検証の記録

[SPEC.md](SPEC.md) 10章の検証結果。資料の確認日は2026-12-30。

## まとめ

| 番号 | 状態 | 結果 |
|---|---|---|
| V1〜V4 | 保留 | 招待方式を使う場合だけ必要。V6の結果を受けた方針が決まるまで行わない |
| V5 | 実機待ち | 候補の行は公開情報と一致。実際のログでは未確認 |
| V6 | **不適合** | 招待APIはあるが、必要なログイン方式が公式ガイドラインに反する |
| J1〜J4 | 実機待ち | 採用した方式(招待リクエストと承認)の検証。下記の手順で行う |

V6の結果により、仕様書9章(ログインと自動招待)の実装は止めている。

## V6: 招待APIと規約

### 規約

[Creator Guidelines](https://hello.vrchat.com/creator-guidelines)(2026年10月6日更新)の「API Usage / Bots」より:

> You may interact with our API or write applications to interact with our API as long as you follow some general guidelines.

> Do not request log-in information from users in any situation. You should never ask for or store someone's VRChat credentials. This includes usernames, passwords, login or auth tokens, and/or session data.

APIを使うアプリ自体は認められている。一方で、認証情報を求めることと、セッションを保存することは禁じられている。
仕様書の「アプリの画面でログインし、セッションCookieをDPAPIで保存する」は、暗号化の有無に関係なくこれに反する。
同じページに、代わりになるOAuthは提供していないとも書かれている。

[利用規約](https://hello.vrchat.com/legal)(2026年11月10日発効)にも、VRChatが提供していない自動化手段でのアクセスを制限する条項がある。

### API

非公式の資料(npmの `vrchat` 2.28.0 と [vrchat.community](https://vrchat.community/reference/invite-user))で確認。実際の呼び出しはしていない。

- `POST /invite/{userId}`、本文は `{ "instanceId": "...", "messageSlot": 0 }`(`messageSlot` は省略可)
- 401: 認証Cookieがない。403: 相手がフレンドではない
- どのアカウントで送るかをCookieで決めるため、ログインなしでは使えない

## V5: ログの形式(資料での確認のみ)

公開されている解析ツールの記述では、次の行が使われている。公式の資料はない。

- 入室開始: `[Behaviour] Joining wrld_...:...`
- 読み込み完了: `[Behaviour] Finished entering world.`
- 退室: `[Behaviour] OnLeftRoom`

ワールド側のスクリプトも同じログに任意の行を書ける。偽の `Finished entering world.` を出す例も報告されている。
実装では、直前の `Joining` と組になった完了行だけを入室として扱う必要がある。

## 起動リンク(資料での確認のみ)

`&launch=1` を付けると起動中のVRChatでメニューが開くことは、[2025.3.2の更新情報](https://docs.vrchat.com/docs/vrchat-202532)に記載がある。最新の2026.4.2での動作は未確認。

## 代替案

2人ともVRC+に加入していないため、グループを使う案は採用しない(グループの作成にVRC+が必要とされるため)。

### 採用: Inviteのまま、毎回承認する

後から来る側がゲーム内で招待をリクエストし、在室側が承認する。使い方は [README.md](README.md)。

- 必須条件1、3、4、5を満たす見込み。条件2(承認不要)は見送る。
- VRC+、アプリからのログイン、中継サーバーのどれも要らない。

### 採用しない案

- **仕様書どおりのログイン方式:** ガイドラインに反し、2人のアカウントが処分されるおそれがある。
- **グループ:** VRC+が必要とされる。
- **「だれでもおいで(Join Me)」による自動承認:** 他のフレンドも入れてしまうため、利用者が不可と判断した。
- **Friendsインスタンス:** 常にフレンド全員が入れる。

## 実機での検証手順

Aがホームワールドを「Invite」で開き、ステータスを「オンライン」にして中にいる状態から始める。Bは別の場所にいる。

| 番号 | 操作 | 確かめること | 結果 |
|---|---|---|---|
| J1 | BがAに招待をリクエストし、Aが承認する | Bが同じ部屋に入れるか | |
| J2 | Bが抜け、もう一度リクエストする | 同じように戻れるか | |
| J3 | Aが抜け、Bだけが残る。AがBにリクエストし、Bが承認する | Aが同じ部屋に戻れるか | |
| J4 | AとBを入れ替えてJ1を行う | 同じ結果になるか | |

### V5: ログの採取

アプリを作ると決めた場合だけ行う。

起動、ホームへの到着、別ワールドへの移動、「ホームに帰る」、終了を一通り行ってから実行する。
ユーザーID、グループID、nonceは伏せて表示される。

```powershell
$log = Get-ChildItem "$env:USERPROFILE\AppData\LocalLow\VRChat\VRChat\output_log_*.txt" | Sort-Object LastWriteTime | Select-Object -Last 1
Select-String -Path $log.FullName -Pattern 'Joining wrld_','Finished entering world','OnLeftRoom','OnApplicationQuit' | ForEach-Object {
  $_.Line -replace 'usr_[0-9a-zA-Z-]+','usr_XXXX' -replace 'grp_[0-9a-zA-Z-]+','grp_XXXX' -replace 'nonce\([^)]*\)','nonce(XXXX)'
}
```

上のスクリプトは、Windowsでの実行確認をしていない。
