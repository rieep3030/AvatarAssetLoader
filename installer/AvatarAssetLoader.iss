; AvatarAssetLoaderのインストーラー。release.ymlから、次の2種類を作る
;   ISCC /DAppVersion=0.6.0 /DExe=<exeの場所> AvatarAssetLoader.iss            本体をダウンロードする
;   ISCC /DAppVersion=0.6.0 /DExe=<exeの場所> /DOffline AvatarAssetLoader.iss  本体が入っている
; Inno Setup 6.5以降が必要

#define Name "AvatarAssetLoader"
#define ExeName Name + ".exe"
#define Repository "https://github.com/rieep3030/AvatarAssetLoader"
; ダウンロード元。確認のときだけ、/DUrl=で変える
#ifndef Url
  #define Url Repository + "/releases/download/v" + AppVersion + "/" + ExeName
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

[Languages]
Name: "ja"; MessagesFile: "compiler:Languages\Japanese.isl"

[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"; Flags: unchecked

[Files]
#ifdef Offline
Source: "{#Exe}"; DestDir: "{app}"; DestName: "{#ExeName}"; Flags: ignoreversion
#else
; 作ったときのexeとSHA-256が違えば、入れずに中止する
Source: "{#Url}"; DestDir: "{app}"; DestName: "{#ExeName}"; ExternalSize: {#FileSize(Exe)}; Hash: "{#GetSHA256OfFile(Exe)}"; Flags: external download ignoreversion
#endif

[Icons]
Name: "{autoprograms}\{#Name}"; Filename: "{app}\{#ExeName}"
Name: "{autodesktop}\{#Name}"; Filename: "{app}\{#ExeName}"; Tasks: desktopicon

[Run]
Filename: "{app}\{#ExeName}"; Description: "{cm:LaunchProgram,{#Name}}"; Flags: nowait postinstall skipifsilent

; 登録データ（%LOCALAPPDATA%\AvatarAssetLoader）は、ここで作らないため、アンインストールしても残る
