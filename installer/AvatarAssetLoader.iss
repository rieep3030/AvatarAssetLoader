; AvatarAssetLoaderのインストーラー。release.ymlから、次の3種類を作る。/DFiles=にはexeと部品のフォルダを指定する
;   ISCC /DAppVersion=0.7.0 /DFiles=<フォルダ> /DArchive=<7z> /DSize=<展開後の大きさ> AvatarAssetLoader.iss  本体（7z）をダウンロードする
;   ISCC /DAppVersion=0.7.0 /DFiles=<フォルダ> /DOffline AvatarAssetLoader.iss      本体が入っている
;   ISCC /DAppVersion=0.7.0 /DFiles=<フォルダ> /DUpdate=<土台の番号> AvatarAssetLoader.iss  アプリの部品だけ。土台が同じ版からの更新に使う
; 土台は.NETやAvaloniaなど、アプリ以外の部品。番号とファイルの一覧をbase.txtに書く
; Inno Setup 6.5以降が必要

#define Name "AvatarAssetLoader"
#define ExeName Name + ".exe"
#define Repository "https://github.com/rieep3030/AvatarAssetLoader"
; ダウンロード元。確認のときだけ、/DUrl=で変える
#ifndef Url
  #define Url Repository + "/releases/download/v" + AppVersion + "/" + Name + ".7z"
#endif

[Setup]
; 更新のときに同じソフトだと見分ける印。公開した後は変えない
AppId={{A4B76FD8-2270-41DE-B81E-D1F27FDE4F27}
AppName={#Name}
AppVersion={#AppVersion}
AppPublisher=rieep3030
AppPublisherURL={#Repository}
VersionInfoVersion={#Pos("-", AppVersion) > 0 ? Copy(AppVersion, 1, Pos("-", AppVersion) - 1) : AppVersion}
; 管理者の権限を求めず、自分のアカウントにだけ入れる（%LOCALAPPDATA%\Programs）
PrivilegesRequired=lowest
DefaultDirName={autopf}\{#Name}
DisableProgramGroupPage=yes
ArchitecturesAllowed=x64compatible
; 右クリックメニューの変更を、すぐエクスプローラーに伝える
ChangesAssociations=yes
ArchitecturesInstallIn64BitMode=x64compatible
SetupIconFile=..\src\AvatarAssetLoader.App\Assets\AppIcon.ico
UninstallDisplayIcon={app}\{#ExeName}
WizardStyle=modern
OutputDir=output
#ifdef Offline
OutputBaseFilename={#Name}-v{#AppVersion}-setup-offline
#elif defined(Update)
OutputBaseFilename={#Name}-v{#AppVersion}-update-{#Update}
#else
OutputBaseFilename={#Name}-v{#AppVersion}-setup
#endif
#if !defined(Offline) && !defined(Update)
; 7zを展開する方式。既定のままでは展開できない
ArchiveExtraction=enhanced/nopassword
#endif

[Languages]
Name: "ja"; MessagesFile: "compiler:Languages\Japanese.isl"

[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"; Flags: unchecked
Name: "contextmenu"; Description: "zip・7z・rar・unitypackageの右クリックメニューに追加する"; GroupDescription: "エクスプローラー:"

[Files]
#ifdef Offline
Source: "{#Files}\*"; DestDir: "{app}"; Flags: ignoreversion
#elif defined(Update)
Source: "{#Files}\{#Name}*"; DestDir: "{app}"; Flags: ignoreversion
#else
; 作ったときの7zとSHA-256が違えば、入れずに中止する
Source: "{#Url}"; DestDir: "{app}"; DestName: "{#Name}.7z"; ExternalSize: {#Size}; Hash: "{#GetSHA256OfFile(Archive)}"; Flags: external download extractarchive ignoreversion
#endif

; 右クリックメニュー。一度に100件まで選べるように、Playerを指定する
#sub ContextMenu
  #define Key "Software\Classes\SystemFileAssociations\" + Extensions[I] + "\shell\" + Name
Root: HKCU; Subkey: "{#Key}"; ValueType: none; Flags: deletekey; Tasks: not contextmenu
Root: HKCU; Subkey: "{#Key}"; ValueType: string; ValueName: "MUIVerb"; ValueData: "{#Name}"; Flags: uninsdeletekey; Tasks: contextmenu
Root: HKCU; Subkey: "{#Key}"; ValueType: string; ValueName: "Icon"; ValueData: """{app}\{#ExeName}"""; Tasks: contextmenu
Root: HKCU; Subkey: "{#Key}"; ValueType: string; ValueName: "SubCommands"; ValueData: ""; Tasks: contextmenu
Root: HKCU; Subkey: "{#Key}"; ValueType: string; ValueName: "MultiSelectModel"; ValueData: "Player"; Tasks: contextmenu
Root: HKCU; Subkey: "{#Key}\shell\import"; ValueType: string; ValueName: "MUIVerb"; ValueData: "ファイルの取込"; Tasks: contextmenu
Root: HKCU; Subkey: "{#Key}\shell\import"; ValueType: string; ValueName: "MultiSelectModel"; ValueData: "Player"; Tasks: contextmenu
Root: HKCU; Subkey: "{#Key}\shell\import\command"; ValueType: string; ValueName: ""; ValueData: """{app}\{#ExeName}"" ""%1"""; Tasks: contextmenu
#endsub
#dim Extensions[4] {".zip", ".7z", ".rar", ".unitypackage"}
#define I
[Registry]
#for {I = 0; I < 4; I++} ContextMenu

[Icons]
Name: "{autoprograms}\{#Name}"; Filename: "{app}\{#ExeName}"
Name: "{autodesktop}\{#Name}"; Filename: "{app}\{#ExeName}"; Tasks: desktopicon

[Run]
Filename: "{app}\{#ExeName}"; Description: "{cm:LaunchProgram,{#Name}}"; Flags: nowait postinstall skipifsilent

; 登録データ（%LOCALAPPDATA%\AvatarAssetLoader）は、ここで作らないため、アンインストールしても残る

[Code]
// アプリからの更新（/UPDATE=1）では、終わったら開き直す。失敗したときも、前の版を開く
procedure DeinitializeSetup;
var
  Code: Integer;
begin
  if ExpandConstant('{param:UPDATE|0}') <> '1' then Exit;
  try
    Exec(ExpandConstant('{app}\{#ExeName}'), '', '', SW_SHOWNORMAL, ewNoWait, Code);
  except
    Log(GetExceptionMessage);
  end;
end;

#ifdef Update
// 土台が違うと動かないため、入れずに中止する
function PrepareToInstall(var NeedsRestart: Boolean): String;
var
  Lines: TArrayOfString;
begin
  Result := 'このアップデート用ファイルは、現在のバージョンには使えません。名前に「setup」と付いたファイルをお使いください。';
  if LoadStringsFromFile(ExpandConstant('{app}\base.txt'), Lines) then
    if GetArrayLength(Lines) > 0 then
      if Lines[0] = '{#Update}' then Result := '';
end;
#else
var
  OldFiles: TArrayOfString;

// 前の版の土台にあって、新しい版にないファイルを消す。一覧にないファイルには触れない
procedure CurStepChanged(CurStep: TSetupStep);
var
  NewFiles: TArrayOfString;
  I, J: Integer;
  Keep: Boolean;
begin
  if CurStep = ssInstall then LoadStringsFromFile(ExpandConstant('{app}\base.txt'), OldFiles);
  if CurStep <> ssPostInstall then Exit;
  if not LoadStringsFromFile(ExpandConstant('{app}\base.txt'), NewFiles) then Exit;
  for I := 1 to GetArrayLength(OldFiles) - 1 do
  begin
    // ほかの場所を指す書き方は受け付けない
    Keep := (OldFiles[I] = '') or (Pos('\', OldFiles[I]) > 0) or (Pos('/', OldFiles[I]) > 0) or (Pos(':', OldFiles[I]) > 0);
    for J := 1 to GetArrayLength(NewFiles) - 1 do
      if CompareText(OldFiles[I], NewFiles[J]) = 0 then Keep := True;
    if not Keep then DeleteFile(ExpandConstant('{app}\') + OldFiles[I]);
  end;
end;
#endif

#if !defined(Offline) && !defined(Update)
// 7zの中のexeは使用中か調べられないため、ここで伝えて、起動中なら閉じてもらう
procedure RegisterExtraCloseApplicationsResources;
begin
  RegisterExtraCloseApplicationsResource(False, ExpandConstant('{app}\{#ExeName}'));
end;
#endif
