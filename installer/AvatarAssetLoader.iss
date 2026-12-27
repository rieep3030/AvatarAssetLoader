; AvatarAssetLoaderのインストーラー。release.ymlから、次の3種類を作る。/DFiles=にはexeと部品のフォルダを指定する
;   ISCC /DAppVersion=0.7.0 /DFiles=<フォルダ> /DArchive=<7z> /DSize=<展開後の大きさ> AvatarAssetLoader.iss  本体（7z）をダウンロードする
;   ISCC /DAppVersion=0.7.0 /DFiles=<フォルダ> /DOffline AvatarAssetLoader.iss      本体が入っている
;   ISCC /DAppVersion=0.7.0 /DFiles=<フォルダ> /DUpdate=<土台の番号> AvatarAssetLoader.iss  アプリの部品だけ。土台が同じ版からの更新に使う
; 土台は.NETやAvaloniaなど、アプリ以外の部品。番号とファイルの一覧をbase.txtに書く
; Inno Setup 6.5以降が必要

#if Ver < EncodeVer(6, 5, 0)
  #error Inno Setup 6.5 or later is required
#endif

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
; release.ymlで作る上書き対象の一覧。アプリのフォルダには配置しない
#ifdef Update
Source: "{#Files}\..\delta-files.txt"; DestName: "targets.txt"; Flags: dontcopy
#else
Source: "{#Files}\..\full-files.txt"; DestName: "targets.txt"; Flags: dontcopy
#endif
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
Root: HKCU; Subkey: "{#Key}\shell\import"; ValueType: string; ValueName: "MUIVerb"; ValueData: "ファイルを取り込む"; Tasks: contextmenu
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
var
  OldFiles, Targets: TArrayOfString;
  RollbackNeeded: Boolean;

function InitializeUninstall: Boolean;
begin
  Result := not CheckForMutexes('Local\AvatarAssetLoader-Running');
  if not Result and not UninstallSilent then
    MsgBox('AvatarAssetLoaderを閉じてから、もう一度アンインストールしてください。', mbInformation, MB_OK);
end;


// 配布物に含まれるファイルだけを、上書きが始まる前に退避する
procedure BackupInstalledFiles;
var
  I: Integer;
  Src, Dest: String;
begin
  ExtractTemporaryFile('targets.txt');
  if not LoadStringsFromFile(ExpandConstant('{tmp}\targets.txt'), Targets) then
    RaiseException('ファイル一覧を読み込めませんでした。');
  for I := 0 to GetArrayLength(Targets) - 1 do
  begin
    Src := ExpandConstant('{app}\') + Targets[I];
    Dest := ExpandConstant('{tmp}\backup-') + IntToStr(I);
    if FileExists(Src) and not CopyFile(Src, Dest, True) then
      RaiseException('現在のファイルをバックアップできませんでした。');
  end;
  RollbackNeeded := True;
end;

// 上書きされる前に中断したファイルは、使用中で書き込めなくても戻す必要がない
function IsSameFile(const A, B: String): Boolean;
begin
  Result := False;
  try
    if FileExists(A) and FileExists(B) then Result := GetSHA256OfFile(A) = GetSHA256OfFile(B);
  except
    Log(GetExceptionMessage);
  end;
end;

function RestoreFile(const Src, Dest: String): Boolean;
var
  I: Integer;
begin
  for I := 1 to 5 do
  begin
    Result := IsSameFile(Src, Dest) or CopyFile(Src, Dest, False);
    if Result then Exit;
    Sleep(1000); // ウイルス対策ソフトなどが、一時的に使っていることがある
  end;
end;

function RestoreInstalledFiles: Boolean;
var
  I: Integer;
  Src, Dest: String;
begin
  Result := True;
  for I := 0 to GetArrayLength(Targets) - 1 do
  begin
    Src := ExpandConstant('{tmp}\backup-') + IntToStr(I);
    Dest := ExpandConstant('{app}\') + Targets[I];
    if FileExists(Src) then
    begin
      if not RestoreFile(Src, Dest) then Result := False;
    end
    else if FileExists(Dest) and not DeleteFile(Dest) then Result := False;
  end;
end;

// アプリからの更新（/UPDATE=1）では、終わったら開き直す。失敗したときも、前の版を開く
procedure DeinitializeSetup;
var
  Code: Integer;
begin
  if RollbackNeeded and not RestoreInstalledFiles then
  begin
    DeleteFile(ExpandConstant('{app}\base.txt'));
    Log('Restore failed. Do not restart.');
    // アプリからの更新では、案内を出さないと、アプリが黙って消えたように見える
    if ExpandConstant('{param:UPDATE|0}') = '1' then
      MsgBox('復元に失敗しました。オフライン版（-setup-offline.exe）で再インストールしてください。', mbError, MB_OK)
    else
      SuppressibleMsgBox('復元に失敗しました。オフライン版（-setup-offline.exe）で再インストールしてください。', mbError, MB_OK, IDOK);
    Exit;
  end;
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
  Result := 'このファイルでは現在のバージョンを更新できません。通常版のインストーラー（-setup.exe）を使用してください。';
  if LoadStringsFromFile(ExpandConstant('{app}\base.txt'), Lines) then
    if GetArrayLength(Lines) > 0 then
      if Lines[0] = '{#Update}' then Result := '';
end;
#endif

// 前の版の土台にあって、新しい版にないファイルを消す。一覧にないファイルには触れない
procedure CurStepChanged(CurStep: TSetupStep);
var
  NewFiles: TArrayOfString;
  I, J: Integer;
  Keep: Boolean;
begin
  if CurStep = ssInstall then
  begin
    BackupInstalledFiles;
#ifdef CheckRollback
    // AfterInstallの例外は無視されるため、失敗を伝播するssInstallで上書きと中断を模擬
    if not SaveStringToFile(ExpandConstant('{app}\AvatarAssetLoader.dll'), 'changed', False) then
      RaiseException('Test write failed');
    Log('Rollback test: file replaced');
    RaiseException('Rollback test');
#endif
    LoadStringsFromFile(ExpandConstant('{app}\base.txt'), OldFiles);
  end;
  if CurStep <> ssPostInstall then Exit;
  RollbackNeeded := False;
#ifndef Update
  if not LoadStringsFromFile(ExpandConstant('{app}\base.txt'), NewFiles) then Exit;
  for I := 1 to GetArrayLength(OldFiles) - 1 do
  begin
    // ほかの場所を指す書き方は受け付けない
    Keep := (OldFiles[I] = '') or (Pos('\', OldFiles[I]) > 0) or (Pos('/', OldFiles[I]) > 0) or (Pos(':', OldFiles[I]) > 0);
    for J := 1 to GetArrayLength(NewFiles) - 1 do
      if CompareText(OldFiles[I], NewFiles[J]) = 0 then Keep := True;
    if not Keep then DeleteFile(ExpandConstant('{app}\') + OldFiles[I]);
  end;
#endif
end;

#if !defined(Offline) && !defined(Update)
// 7zの中のexeは使用中か調べられないため、ここで伝えて、起動中なら閉じてもらう
procedure RegisterExtraCloseApplicationsResources;
begin
  RegisterExtraCloseApplicationsResource(False, ExpandConstant('{app}\{#ExeName}'));
end;
#endif
