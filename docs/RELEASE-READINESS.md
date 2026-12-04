# 릴리스 절차와 재배포 조건

## 현재 상태

- **v1.0.0 (2026-12-04):** 공개 저장소 [Mackeabit/DiskScope](https://github.com/Mackeabit/DiskScope)에 소스 코드(MIT)와 Windows x64 실행 ZIP을 게시한다. 저장소 이력은 이 버전에서 새로 시작했다. 이전의 0.1.0-preview.1(실행 ZIP만 공개, 소스 비공개)은 정리했다.
- 실행 ZIP은 코드 서명되지 않았다. 코드 서명 인증서는 구매하지 않았다.
- 검증 범위와 측정값은 [검증 문서](VERIFICATION.md)를 따른다.

## 릴리스 절차

1. 버전을 맞춘다: `src/DiskScope.App/DiskScope.App.csproj`와 `src/DiskScope.Launcher/DiskScope.Launcher.csproj`의 `<Version>`, `tools/package-binary.ps1`의 기본 ZIP 이름, [portable-readme.txt](portable-readme.txt), [RELEASE-NOTES.md](RELEASE-NOTES.md).
2. [빌드 안내](BUILDING.md)대로 locked restore, 정확성 검사 두 가지(기본·`--compatibility`), `pwsh -NoProfile -File tools/publish.ps1`을 실행한다. UI 변경이 있으면 UI 계측 빌드도 실행한다.
3. `pwsh -NoProfile -File tools/package-binary.ps1 -ArchivePath artifacts/DiskScope-<버전>-win-x64.zip`으로 ZIP을 만들고, ZIP의 SHA-256을 `SHA256SUMS.txt`에 기록한다. ZIP에는 원본 C#/XAML/프로젝트/PDB 파일이 없어야 한다.
4. 태그 `v<버전>`으로 GitHub Release를 만들고 ZIP과 `SHA256SUMS.txt`를 첨부한다. 본문은 RELEASE-NOTES의 약관 안내를 유지하고 상대 링크를 태그 주소로 바꾼다.
5. 게시 후 로그인 없이 받은 자산의 해시를 `SHA256SUMS.txt`와 대조한다.

의존성 버전을 바꾸면 `tools/collect-licenses.ps1`로 고지를 다시 모으고 바이너리 약관을 다시 검토한다. Win2D는 1.4.0 이외의 버전이면 수집 스크립트가 중단된다.

## Win2D와 실행 파일 재배포 조건

Win2D의 **공개 소스는 MIT**, **Microsoft가 서명한 NuGet 바이너리는 별도 Microsoft 약관**이다. 공식 패키지 빌드 스크립트도 이 두 경로를 구분한다. 1.4.0 패키지에 기록된 Microsoft URL의 2025-03-13 보관본을 확보해 [원본 HTML](../licenses/Microsoft.Graphics.Win2D/1.4.0/LICENSE.html), [읽기용 본문](../licenses/Microsoft.Graphics.Win2D/1.4.0/LICENSE.txt), [출처·해시](../licenses/Microsoft.Graphics.Win2D/1.4.0/provenance.json)를 포함했다. [상세 근거](../licenses/SUPPLEMENTAL.md).

Win2D 2.a.i는 개발한 프로그램에 object code를 포함해 배포할 수 있도록 한다. 2.a.ii–iii에 따라 앱의 실질적 기능과 저작권 고지, 외부 이용자·재배포자 보호 조건, Windows용 배포, 기존 고지 유지 등이 필요하다. **Microsoft에 대한 배포자의 배상·방어 의무도 포함**되어 있으며 MIT 채택이나 고지 파일 추가로 없어지지 않는다. Windows App SDK 2.5.1 역시 3.a.i에서 자체 포함 앱의 재배포를 허용하고 3.b–c에서 별도 조건을 둔다.

[BINARY-TERMS.txt](../BINARY-TERMS.txt)와 전체 라이선스를 소스·실행 폴더에 포함했고, [릴리스 노트](RELEASE-NOTES.md)에 다운로드 전 약관 안내를 둔다. 게시 시 이를 자산 링크와 함께 유지하고 재배포 시에도 전달해야 한다. 약관 파일의 존재만으로 모든 국가에서 유효한 동의가 성립한다고 단정하지 않는다. 소스 MIT의 권리는 축소하지 않으며 Microsoft DLL을 MIT로 재라이선스하지 않는다.

이 결론은 패키지 메타데이터·Microsoft 보관 원문·공식 빌드 스크립트에 근거한다. 출판자의 별도 서면 확인을 받았다는 의미는 아니다. 공개 저장소에서 해석되지 않는 패키지 source commit은 그대로 한계로 기록했으며 정확한 소스 재현 빌드를 검증했다고 주장하지 않는다.

## 남은 검증

1. **깨끗한 PC:** 개발 도구·런타임이 없는 PC에서 실행·스캔·취소·재스캔·Explorer 표시·창 이동/크기 변경을 확인하는 작업이 남아 있다. 개발 PC 성공으로 대체하지 않는다.
2. **지원 표시:** .NET 10의 공식 지원 OS 목록과 실제 실행 관찰은 다르다. [Microsoft의 지원 목록](https://github.com/dotnet/core/blob/main/release-notes/10.0/supported-os.md). 특정 Windows 버전에 대한 공급업체 지원을 약속하지 않는다.
3. **배포 품질:** 화면 읽기 프로그램·고대비·150% 이상 배율 모니터의 첫 실행 크기·클라우드 드라이브는 미검증으로 표시한다. 실행 파일은 코드 서명되지 않았다.
