; AvatarAssetLoaderのインストーラー。release.ymlから、次の2種類を作る
;   ISCC /DAppVersion=0.7.0 /DExe=<exeの場所> /DArchive=<7zの場所> AvatarAssetLoader.iss  本体（7z）をダウンロードする
;   ISCC /DAppVersion=0.7.0 /DExe=<exeの場所> /DOffline AvatarAssetLoader.iss             本体が入っている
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
#else
OutputBaseFilename={#Name}-v{#AppVersion}-setup
#endif
#ifndef Offline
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
Source: "{#Exe}"; DestDir: "{app}"; DestName: "{#ExeName}"; Flags: ignoreversion
#else
; 作ったときの7zとSHA-256が違えば、入れずに中止する
Source: "{#Url}"; DestDir: "{app}"; DestName: "{#Name}.7z"; ExternalSize: {#FileSize(Exe)}; Hash: "{#GetSHA256OfFile(Archive)}"; Flags: external download extractarchive ignoreversion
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

#ifndef Offline
// 7zの中のexeは使用中か調べられないため、ここで伝えて、起動中なら閉じてもらう
procedure RegisterExtraCloseApplicationsResources;
begin
  RegisterExtraCloseApplicationsResource(False, ExpandConstant('{app}\{#ExeName}'));
end;
#endif
