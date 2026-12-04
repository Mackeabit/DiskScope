# DiskScope

![DiskScope icon](src/DiskScope.App/Assets/DiskScope.png)

Windows용 **읽기 전용 디스크 공간 탐색기**입니다. 일반 권한으로 드라이브나 폴더를 스캔하고 큰 파일·폴더와 공간 분포를 목록·트리맵으로 살펴봅니다. UI 언어는 한국어이며, 차콜·중성 회색의 다크 테마와 Pretendard를 사용합니다. 폰트가 포함되어 있어 별도 설치가 필요하지 않습니다.

**[최신 버전 다운로드](https://github.com/Mackeabit/DiskScope/releases/latest)** · [변경 사항](docs/RELEASE-NOTES.md) · 소스 코드는 [MIT](LICENSE)로 공개합니다.

Windows 10 Pro 22H2와 Windows 11 Pro(빌드 26200) x64 개발 PC에서 검증했습니다. 개발 도구가 없는 깨끗한 PC의 실행 검증은 남아 있습니다. Windows App SDK **2.5.1**을 고정합니다.

## 실행

[Releases](https://github.com/Mackeabit/DiskScope/releases)의 `DiskScope-<버전>-win-x64.zip`을 **폴더 전체로 압축 해제**하고 최상위 `DiskScope.App.exe`를 실행하세요. 옆의 `app` 폴더(런타임·DLL·폰트·라이선스)를 함께 유지해야 합니다. 설치나 관리자 권한은 필요하지 않습니다. 실행 파일은 코드 서명되지 않아 Windows 보안 경고가 표시될 수 있습니다. 내려받은 ZIP은 같은 릴리스의 `SHA256SUMS.txt`와 비교할 수 있습니다.

실행 파일에 포함된 Microsoft 구성요소는 별도 약관을 따릅니다. 사용·재배포 전에 [바이너리 이용·배포 조건](BINARY-TERMS.txt)과 링크된 전체 약관을 읽고 동의해야 합니다.

1. 첫 화면의 드라이브 카드를 누르면 그 드라이브 전체를 바로 스캔합니다. 다른 폴더는 경로를 입력하거나 선택한 뒤 **스캔 시작**(Enter·F5)을 누릅니다. 드라이브 전체 스캔은 드라이브 사용량 대비 대략적인 진행률을 표시합니다. 마지막으로 스캔한 경로는 다음 실행 때 경로 칸에 채워집니다.
2. **취소**하면 확인한 부분 결과를 표시합니다. 재스캔 중에는 이전 결과를 계속 탐색할 수 있습니다.
3. 목록·트리맵에서 항목을 선택하고 폴더를 더블클릭하거나 Enter로 엽니다. Alt+↑ 또는 Backspace는 상위 폴더로, 위쪽 경로 표시의 폴더 이름을 누르면 그 폴더로 이동합니다. Ctrl+F는 이름 검색, Ctrl+L은 경로 입력으로 이동합니다. 목록의 비율 막대는 현재 폴더 안에서 차지하는 비중이며, 트리맵 타일 위에 마우스를 올리면 이름·크기·비율을 표시합니다.
4. 큰 파일·폴더, 이름, 확장자, 문제 항목으로 결과를 좁힙니다.
5. 항목을 **우클릭**하면 탐색기에서 위치를 표시할 수 있습니다. 폴더는 내용 열기와 상위 위치에서 선택하기를 구분합니다. **탐색기에서 열기** 버튼은 선택한 폴더의 내용 또는 선택한 파일의 위치를 열며, 선택이 없으면 현재 탐색 중인 폴더를 엽니다. 파일 삭제·정리 기능은 없습니다.
6. 결과는 스캔하면서 수집한 시점의 기록입니다. 탐색기에서 삭제·이동한 내용은 **다시 스캔 / F5** 후 반영됩니다. 이미 사라진 경로를 열려고 하면 재스캔 안내를 표시합니다. 스캔 자체도 파일시스템 전체를 한순간에 고정하는 작업은 아닙니다.

## 용량 해석

- **논리 크기:** 파일 이름별 데이터 스트림 길이 합계. 하드링크 이름이 여러 개면 이름마다 셉니다.
- **고유 할당:** 같은 볼륨·파일 ID의 할당 공간을 한 번만 계산합니다. 하드링크 별칭에는 0 B로 표시될 수 있습니다. 삭제 시 확보되는 용량을 의미하지 않습니다.
- **+ 미확인:** 접근 거부·제외·변경 등으로 확정하지 못한 부분이 더 있습니다. 미확인 항목 수는 누락된 바이트 수가 아닙니다.
- 드라이브 사용량과 파일 할당 합계는 시스템 메타데이터·보호된 데이터·실시간 변경 때문에 다를 수 있습니다.

NTFS 압축·희소 파일·상주 데이터와 대체 데이터 스트림을 검증했습니다. 재분석 지점과 클라우드/오프라인 표식은 기본적으로 따라가지 않습니다. 실제 클라우드 제공자에서 다운로드가 발생하지 않는지의 검증은 남아 있습니다. 로컬 디스크 외에 RAM 디스크·VHD·암호화 컨테이너·SUBST 드라이브도 스캔합니다. UNC·네트워크 스캔과 관리자 전용 고속 스캐너는 지원하지 않습니다.

SSD에서는 여러 작업 스레드가 폴더를 나눠 읽습니다. Windows 11 개발 PC에서 `C:\Windows`(항목 약 38만 개)를 약 8초에 스캔했습니다(0.1.0-preview.1은 약 43초). 측정 조건은 [검증 문서](docs/VERIFICATION.md)에 있습니다.

## 빌드와 검증

Windows x64, PowerShell **7.6 이상**, .NET SDK **10.0.403**이 필요합니다. [빌드 안내](docs/BUILDING.md)에서 개발 PC 조건을 확인하세요.

필요한 버전 참조와 잠금 파일을 기록하며, `restore`는 공식 NuGet 저장소에서 패키지를 받습니다. Win2D **1.4.0**, Windows App SDK **2.5.1** 고정은 유지됩니다. [NuGet 복원 안내](https://learn.microsoft.com/en-us/nuget/consume-packages/package-restore).

받은 구성요소에는 각자의 약관이 적용됩니다. [외부 구성요소 고지](THIRD-PARTY-NOTICES.md)를 먼저 확인하세요. 직접 빌드한 실행 파일을 다른 사람에게 배포할 때도 포함된 라이브러리의 재배포 조건을 따라야 합니다. 개발 도구 설치와 빌드가 필요한 방식이며, 완성된 실행 ZIP을 내려받아 실행하는 방식과는 준비 과정이 다릅니다.

```powershell
.\tools\dotnet.ps1 restore DiskScope.slnx --locked-mode --source https://api.nuget.org/v3/index.json
.\tools\dotnet.ps1 run --project tests/DiskScope.Verification -c Release --no-restore
.\tools\dotnet.ps1 run --project tests/DiskScope.Verification -c Release --no-restore -- --compatibility
pwsh -NoProfile -File tools/publish.ps1
.\tools\run.ps1
```

- [용량 계산·안전 경계](docs/ACCOUNTING.md)
- [검증 결과와 성능 측정](docs/VERIFICATION.md)
- [릴리스 절차·재배포 조건·남은 검증](docs/RELEASE-READINESS.md)
- [기여 안내](CONTRIBUTING.md) · [보안 제보](SECURITY.md)

## 라이선스와 개인정보

DiskScope 원본 코드와 아이콘은 [MIT](LICENSE)입니다. Pretendard Variable 1.3.9는 [SIL Open Font License 1.1](licenses/Pretendard/1.3.9/OFL.txt)에 따라 원본 그대로 포함했습니다. .NET·Windows App SDK·Win2D 등은 [외부 구성요소 고지](THIRD-PARTY-NOTICES.md)를 따릅니다. Win2D의 Microsoft 서명 NuGet 바이너리는 소스 MIT가 아닌 별도 Microsoft 약관으로 조건부 재배포됩니다. [확인 근거](licenses/SUPPLEMENTAL.md).

DiskScope 코드는 파일 내용 대신 메타데이터를 읽으며 스캔 결과를 외부로 업로드하지 않습니다. 결과는 메모리에 보관합니다. 예외 발생 시 마지막 오류가 `%LOCALAPPDATA%/DiskScope/last-error.txt`에 기록될 수 있으며, 경로가 포함될 수 있으므로 공유 전 가려 주세요. 마지막으로 스캔한 경로 하나만 `%LOCALAPPDATA%/DiskScope/settings.json`에 저장하며 스캔 결과는 저장하지 않습니다.

## English

DiskScope is a read-only, ordinary-user Windows disk-space explorer with a Korean UI. It visualizes logical size and unique allocated space with hardlink accounting, search, virtualized lists and a treemap, and scans folders in parallel on SSDs. Results retain collected metadata until rescanned. Download the Windows x64 ZIP from [Releases](https://github.com/Mackeabit/DiskScope/releases), extract the entire folder and run `DiskScope.App.exe`. The executable is unsigned; it was tested on Windows 10 and Windows 11 development PCs, and clean-machine operation remains unverified. Read and agree to the [binary component terms](BINARY-TERMS.txt) before using or redistributing the bundled Microsoft components. Original code and artwork: [MIT](LICENSE); bundled dependencies retain their own licenses.
