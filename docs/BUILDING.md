# 빌드와 실행

## 환경

Windows x64, PowerShell **7.6 이상**, .NET SDK 10.0.403과 Windows 네이티브 빌드 도구가 필요하다. 아래 명령은 PowerShell 7.6+(`pwsh`)에서 실행한다. `layout-portable.ps1`이 SDK의 net10.0 `Microsoft.NET.HostModel.dll`을 불러오므로 .NET 10 이상에서 동작하는 PowerShell이 필요하며, `collect-licenses.ps1`도 `[IO.Path]::GetRelativePath`를 사용한다. Windows PowerShell 5.1이나 PowerShell 7.4/7.5에서는 publish가 실패한다. 검증 호스트에는 Windows SDK와 Visual Studio 2022/Build Tools가 이미 설치되어 있었다. 개발 도구가 전혀 없는 새 PC에서의 최소 빌드 구성은 아직 검증하지 않았다.

`global.json`은 SDK feature band를 고정한다. `tools/dotnet.ps1`은 PATH의 `dotnet`, `%LOCALAPPDATA%\Microsoft\dotnet-diskscope`, `%USERPROFILE%\.dotnet` 순서로 적합한 SDK를 찾으며, 전역 PATH를 바꾸거나 소프트웨어를 설치하지 않는다. `layout-portable.ps1`은 같은 스크립트가 고른 SDK의 HostModel과 apphost 템플릿을 사용한다(apphost는 SDK packs 또는 NuGet 캐시). 패키지의 exact version과 lock file을 유지한다.

| 의존성 | 버전 |
| --- | --- |
| Windows App SDK | 2.5.1 |
| Windows SDK BuildTools | 10.0.28000.2957 |
| Win2D | 1.4.0 |
| CommunityToolkit.Mvvm | 8.4.2 |

## 명령

```powershell
.\tools\dotnet.ps1 --info
.\tools\dotnet.ps1 restore DiskScope.slnx --locked-mode --source https://api.nuget.org/v3/index.json
.\tools\dotnet.ps1 run --project tests/DiskScope.Verification -c Release --no-restore
# Run the same fixtures with NtQueryDirectoryFile forced for directory enumeration:
.\tools\dotnet.ps1 run --project tests/DiskScope.Verification -c Release --no-restore -- --compatibility
pwsh -NoProfile -File tools/publish.ps1
.\tools\run.ps1 -Path 'C:\'
```

실제 폴더의 읽기 전용 성능 측정(합계만 출력하고 경로·이름은 출력하지 않는다):

```powershell
# 3회 반복, worker 수 기본값(SSD: 논리 CPU의 절반, 2–6개)
.\tools\dotnet.ps1 run --project tests/DiskScope.Verification -c Release --no-restore -- --perf 'C:\Windows' 3
# worker 수 지정(예: 1개로 이전 단일 worker 방식과 비교)
.\tools\dotnet.ps1 run --project tests/DiskScope.Verification -c Release --no-restore -- --perf 'C:\Windows' 1 1
# 단계별(열거/열기/상대 열기/검사) 시간과 native 호출별 평균 시간
.\tools\dotnet.ps1 run --project tests/DiskScope.Verification -c Release --no-restore -- --perf-breakdown 'C:\Windows'
.\tools\dotnet.ps1 run --project tests/DiskScope.Verification -c Release --no-restore -- --perf-ops 'C:\Windows'
```

공개 소스에는 외부 DLL과 `.nupkg`를 포함하지 않는다. 위 `restore` 명령이 공식 NuGet 피드를 사용해 사용자 PC의 캐시에 필요한 의존성을 받는다. 이미 동일 패키지가 캐시에 있으면 재사용한다. 버전은 프로젝트와 lock file에 고정되어 있으며 라이선스는 [외부 고지](../THIRD-PARTY-NOTICES.md)를 따른다. 소스만 공개해 이용자가 직접 빌드하는 경우에도, 이용자가 완성한 실행 파일을 다시 배포한다면 포함된 바이너리의 재배포 조건이 적용된다.

정확성 검사는 일반 권한으로 실행한다. 프로젝트의 `artifacts/verification/` 아래에 파일·하드링크·희소/압축 파일·ADS·junction을 만든다. 목록 권한 거부 검사는 자체 fixture의 ACL을 변경하고 `finally`에서 복원한다. 실제 사용자 파일을 수정하지 않는다. 실행 후 fixture가 남는다.

publish는 .NET과 Windows App SDK를 포함한 unpackaged 폴더를 만든다. AOT·trimming·single-file·자동 런타임 설치는 사용하지 않는다. 프로젝트에 `win-x64`가 고정되어 있으므로 명령줄에 RID를 다시 지정하지 않는다.

`tools/layout-portable.ps1`이 최상위 `DiskScope.App.exe`와 `app/` 구조를 만든다. 기존 WinUI 앱·리소스·런타임·약관은 `app/`에 함께 두며, 최상위 EXE는 같은 .NET 10.0.14 런타임을 재사용하는 C# 시작 프로그램으로 연결된다. SDK의 HostWriter와 공식 apphost 템플릿을 사용하며 AppLocal 검색은 바인딩된 managed assembly의 폴더 기준이다. 전역 런타임이나 환경 변수 경로로 fallback하지 않는다. 시작 프로그램은 전달받은 인수를 ArgumentList로 그대로 전달하고 자식 프로세스의 작업 폴더를 app/로 지정한 뒤 종료한다.

`tools/package-binary.ps1 -ArchivePath artifacts/새이름.zip`은 위 실행 폴더를 소스·PDB 제외 확인 후 새 ZIP으로 묶는다. 기존 ZIP은 덮어쓰지 않으며 새 ZIP을 검증한 뒤 체크섬과 함께 교체한다. 최상위 EXE와 app 폴더를 모두 배포해야 한다.

`tools/publish.ps1`은 LICENSE, BINARY-TERMS, 외부 고지와 원문 약관도 복사한다. 원문 약관은 패키지 파일을 바이트 그대로 복사하므로(LF·CRLF 혼재) `.gitattributes`가 `licenses/**`를 변환 없이 저장한다. 그 밖의 텍스트는 `text=auto`로 정규화한다. `tools/collect-licenses.ps1 -NoticesOnly`는 저장된 패키지 목록으로 고지만 갱신하며 restore나 다운로드를 실행하지 않는다. Win2D 1.4.0 약관 파일의 해시와 버전을 검사한다. 다른 버전으로 변경하려면 해당 바이너리의 약관을 별도로 검토해야 한다.

소스 배포본은 이 Git 저장소(태그별 GitHub 자동 소스 압축 포함)다. 실행 ZIP 릴리스 절차와 재배포 조건은 [RELEASE-READINESS.md](RELEASE-READINESS.md)를 따른다.

## 계측과 아이콘

`EnableUiVerification=true`는 별도 UI 계측 빌드에서만 사용한다. 일반 배포 빌드에 자동 스캔 진입점을 포함하지 않는다. UI 계측에서 전체 드라이브를 읽으려면 별도의 명시적 요청이 있어야 한다. 합성 100만 파일 수치는 실제 드라이브 성능으로 해석하지 않는다.

아이콘은 저장 공간 타일과 돋보기로 구성한 원본 벡터다. `tools/create-icon.ps1`이 SVG와 동일한 도형을 Windows System.Drawing으로 16–256 px ICO/PNG로 생성한다. 외부 그림·폰트·아이콘 팩을 사용하지 않는다. 기존 ICO/PNG가 소스에 있으므로 일반 빌드 때 다시 생성할 필요는 없다.

본문과 트리맵의 글꼴은 `Assets/Fonts/PretendardVariable.ttf`에 포함된 Pretendard Variable 1.3.9다. 시스템에 설치하지 않는다. XAML은 앱 리소스 URI, unpackaged Win2D는 실행 폴더에서 계산한 file URI를 사용한다. 폰트 원본과 `licenses/Pretendard/1.3.9/OFL.txt`를 함께 유지한다.

Windows 10에서 2.6.4의 창 이동 지연을 관찰했고 같은 소스의 2.5.1에서 정상 동작을 확인했다. SDK 업데이트는 창 이동·크기 변경·스캔·취소를 실제 Windows 호스트에서 다시 확인한 후 결정한다.
