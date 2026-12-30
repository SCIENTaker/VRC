# 事前検証の記録

[SPEC.md](SPEC.md) 10章の検証結果。資料の確認日は2026-12-30。

## まとめ

| 番号 | 状態 | 結果 |
|---|---|---|
| V1〜V4 | 保留 | 招待方式を使う場合だけ必要。V6の結果を受けた方針が決まるまで行わない |
| V5 | 実機待ち | 候補の行は公開情報と一致。実際のログでは未確認 |
| V6 | **不適合** | 招待APIはあるが、必要なログイン方式が公式ガイドラインに反する |
| G1〜G5 | 実機待ち | 代替案(2人だけのグループ)の検証。下記の手順で行う |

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

### 案1: 2人だけのVRChatグループを使う(推奨)

2人だけの招待制グループを作り、ホームワールドを「グループメンバーのみ」のインスタンスで開く。

| 必須条件 | 見込み |
|---|---|
| 1. AとBだけが入れる | 満たす見込み。種類は「Invite」から「グループメンバーのみ」に変わる |
| 2. 毎回の招待や承認が不要 | 満たす見込み(G1、G2で確認) |
| 3. 1人でも入れる | 満たす見込み |
| 4. VRC+なしで使える | **一部だけ**。グループの作成時に、どちらか1人のVRC+が必要とされる |
| 5. VRChatを改造しない | 満たす |

- アプリにVRChatのログインが要らなくなる。
- 中継サーバーが要るかどうかは、G5の結果で変わる。
- VRC+の要件と、加入をやめた後もグループを使えるかは、公式の原文では未確認。加入前に[公式ヘルプ](https://help.vrchat.com/hc/en-us/articles/11706395001875-Creating-a-Group)で確認する。

### 案2: 招待は手動で行う

アプリは「相手が合流したがっている」と通知し、在室側がゲーム内で招待を送る。VRC+は不要だが、必須条件2を満たさない。

### 採用しない案

- **仕様書どおりのログイン方式:** ガイドラインに反し、2人のアカウントが処分されるおそれがある。
- **Friendsインスタンス:** 招待は不要だが、AとB以外のフレンドも入れる。

## 実機での検証手順

### 準備

1. どちらかのVRC+加入者が、招待制(Invite Only)のグループを作り、相手だけを招待する。
2. 相手のロールに「メンバー限定インスタンスの作成」の権限を付ける。
3. 相手がグループに参加する。

### 部屋のリンクを取り出す

部屋に入った状態で、PowerShellで実行する。今いる部屋のリンクがクリップボードに入る。リンクは相手以外に見せない。

```powershell
$log = Get-ChildItem "$env:USERPROFILE\AppData\LocalLow\VRChat\VRChat\output_log_*.txt" | Sort-Object LastWriteTime | Select-Object -Last 1
$m = Select-String -Path $log.FullName -Pattern '\[Behaviour\] Joining (wrld_\S+)' | Select-Object -Last 1
if ($m) { "vrchat://launch?id=$($m.Matches[0].Groups[1].Value)" | Set-Clipboard; 'コピーしました' } else { '見つかりません' }
```

リンクは `Win + R` の「ファイル名を指定して実行」に貼り付けて開く。

### 検証

Aがホームワールドを「グループメンバーのみ」で開き、リンクをBに送ってから始める。Bへの招待は送らない。

| 番号 | 操作 | 確かめること | 結果 |
|---|---|---|---|
| G1 | BはVRChatを起動し、別の場所にいる。末尾に `&launch=1` を付けたリンクを開く | 参加画面が出て、招待なしで入れるか | |
| G2 | BはVRChatを終了しておき、`&launch=1` なしのリンクを開く | 起動後、Aの部屋に直接着くか | |
| G3 | Aが抜け、Bだけが残る。Aがリンクを開く | 作成者が抜けた部屋に戻れるか | |
| G4 | VRC+に入っていない側が、同じ種類の部屋を新しく開く | 作れるか | |
| G5 | 2人とも抜け、10分ほど待ってから、1人が同じリンクを開く | 入れるか。入れたら、もう1人も同じリンクで合流できるか | |

G5が成功すれば、いつも同じリンクを開くだけで済み、中継サーバーが不要になる可能性がある。

### V5: ログの採取

起動、ホームへの到着、別ワールドへの移動、「ホームに帰る」、終了を一通り行ってから実行する。
ユーザーID、グループID、nonceは伏せて表示される。

```powershell
$log = Get-ChildItem "$env:USERPROFILE\AppData\LocalLow\VRChat\VRChat\output_log_*.txt" | Sort-Object LastWriteTime | Select-Object -Last 1
Select-String -Path $log.FullName -Pattern 'Joining wrld_','Finished entering world','OnLeftRoom','OnApplicationQuit' | ForEach-Object {
  $_.Line -replace 'usr_[0-9a-zA-Z-]+','usr_XXXX' -replace 'grp_[0-9a-zA-Z-]+','grp_XXXX' -replace 'nonce\([^)]*\)','nonce(XXXX)'
}
```

上の2つのスクリプトは、Windowsでの実行確認をしていない。
