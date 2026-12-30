# 事前検証の記録

[SPEC.md](SPEC.md) 10章の検証結果。資料の確認日は2026-12-30。

## まとめ

| 番号 | 状態 | 結果 |
|---|---|---|
| V1〜V4 | 実機待ち | 下の手順R1〜R6で、アプリを使って確かめる |
| V5 | 実機待ち | 候補の行は公開情報と一致。実際のログでは未確認 |
| V6 | **規約上の問題あり** | ガイドラインに反するおそれを伝えたうえで、利用者の指示により自動化を優先して実装した |

## 仕様書からの変更

| 仕様書 | 実装 | 理由 |
|---|---|---|
| アプリの画面でVRChatにログイン | VRChatのサイトで承認するデバイスコード方式 | アプリがパスワードを扱わずに済む |
| 中継サーバー、ペアコード、暗号化 | なし。VRChatの招待リクエストと招待を合図に使う | サーバーの契約や公開が要らず、設定も減る |
| 相手の状態(在室 / 不在)の表示 | 自分の状態と直近の結果だけを表示 | 中継サーバーがないと、相手の在室は分からない |
| APIは2機能だけ | 相手がVRChatにいるかの確認、招待リクエスト、通知の受信、ログアウトを追加 | 中継サーバーの代わり。不在の相手に通知を送らないため |
| 同時に帰ったら先着順 | ユーザーIDの順で決める | 順番を裁定するサーバーがないため |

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

## 残るリスク

- デバイスコード方式でも、セッションの保存はガイドラインに反する。アプリはログイン前に警告を出し、同意を求める。
- デバイスコードのAPIは非公式の資料にだけ載っている。外部アプリからの利用が認められているという記述は見つかっていない。
- `instanceId` の形式は資料の間で揺れがある。ワールドIDを含む形で送り、形式エラー(400)のときだけ短い形で1回試す。

## 実機での検証手順

2人ともREADMEの準備を終えてから行う。

| 番号 | 操作 | 確かめること | 結果 |
|---|---|---|---|
| R1 | 「ブラウザでログイン」を押して承認する | ログイン中と表示され、「待機中です」になるか | |
| R2 | ゲーム内でホームに帰る | アプリが「共有ホームにいます」に変わるか(V5) | |
| R3 | Aがホームにいる。Bは別の場所から「ホームに帰る」を押す | Bに参加画面が開き、1回押すだけで入れるか(V3) | |
| R4 | Aがホームにいる。BはVRChatを終了し、「共有ホームで始める」を押す | BがAの部屋に直接着くか(V1、V2) | |
| R5 | R3の後にAが抜け、Bだけが残る。Aがホームに帰る | 2人が同じ部屋に集まれるか(V4) | |
| R6 | 「今は共有しない」をオンにしてR3を行う | 招待されないか | |

### V5: ログの採取

R2で状態が変わらない場合に行う。

起動、ホームへの到着、別ワールドへの移動、「ホームに帰る」、終了を一通り行ってから実行する。
ユーザーID、グループID、nonceは伏せて表示される。

```powershell
$log = Get-ChildItem "$env:USERPROFILE\AppData\LocalLow\VRChat\VRChat\output_log_*.txt" | Sort-Object LastWriteTime | Select-Object -Last 1
Select-String -Path $log.FullName -Pattern 'Joining wrld_','Finished entering world','OnLeftRoom','OnApplicationQuit' | ForEach-Object {
  $_.Line -replace 'usr_[0-9a-zA-Z-]+','usr_XXXX' -replace 'grp_[0-9a-zA-Z-]+','grp_XXXX' -replace 'nonce\([^)]*\)','nonce(XXXX)'
}
```

上のスクリプトは、Windowsでの実行確認をしていない。
