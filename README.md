# FINAL FANTASY VII 2026 한글 패치

Windows용 **FINAL FANTASY VII 2026 Steam판·GOG판**에 한국어 대사와 메뉴를 적용하는 2026년 11월 21일 통합판입니다. 설치기 하나가 게임 실행 파일을 확인해 해당 판본에 맞는 패치를 선택합니다.

## 패치 내용

- 일본어 원문과 대조해 대사와 튜토리얼을 다듬고, 대사 창의 여백과 상점 메뉴의 정렬을 조정했습니다.
- 시스템 설정, 키보드, 게임 패드, 오토 세이브, 부스트 설정의 글꼴을 고운돋움으로 통일했습니다.
- 배속 단축키를 누를 때마다 **3배속 → 2배속 → 해제** 순서로 바뀝니다. GOG판에도 부스트 메뉴를 추가해 경험치·AP·길 3배 보상을 배틀 강화와 별도로 설정할 수 있습니다.

## 패치 받기

배포용 `FF7_Korean_2026.7z`를 가지고 있다면 새 폴더에 압축을 모두 푸세요. GitHub에서 받는 경우에는 Git과 Git LFS를 설치한 뒤 아래 명령을 실행하세요. 동영상과 필드 데이터 파일 두 개가 Git LFS에 저장되어 있습니다.

```powershell
git lfs install
git clone https://github.com/m4k2g1p9-coder/FF7_Korean_2026.git
```

**Git 없이 ZIP으로 받으려면** 저장소의 **Code → Download ZIP**을 선택하세요. 압축을 푼 뒤 [필드 데이터 jfleve.lgp](common/payload/ff7/workingdir/data/field/jfleve.lgp)가 145,367,602바이트, [엔딩 동영상 ending2.avi](common/payload/ff7/workingdir/data/lang-ja/movies/ending2.avi)가 242,628,903바이트인지 확인하세요. 수백 바이트만 있다면 각 링크에서 **Download raw file**을 눌러 받은 파일을 같은 위치에 넣으세요.

## 설치하고 실행하기

1. 게임을 저장하고 게임과 런처를 모두 종료하세요. 이전 버전을 사용 중이면 아래 **이전 버전에서 업데이트하기** 순서를 먼저 따르세요.
2. 받은 폴더에서 `InstallPatch.exe`를 실행하세요. **게임 실행파일 선택**을 눌러 설치된 게임의 `FFVII.exe`를 고르거나, 해당 게임 폴더 경로를 직접 입력하세요.
3. **호환성 검사**를 누르세요. 설치기는 `FFVII.exe`와 대상 데이터가 지원하는 Steam/GOG 64비트 빌드와 일치하는지 확인합니다. 검사에 통과하면 **설치**를 누르고 완료 메시지를 확인하세요.
4. 게임 폴더 아래의 **`KoreanPatch2026Independent\KoreanLauncher.exe`**로 게임을 시작하세요.

## 이전 버전에서 업데이트하기

이전 통합판의 `InstallPatch.exe`에서 **복원**을 누른 뒤 새 통합판을 설치하세요. 이전 설치기와 원본 백업은 복원이 끝날 때까지 보관하세요.

11월 4일 시험용 독립 보상 추가 패치도 사용했다면 **추가 패치 → 이전 통합판 → 새 통합판 설치** 순서로 진행하세요. [시험용 복원 도구](시험용추가패치_복원/Restore-IndependentReward.ps1)는 `F:\Steam\steamapps\common\FINAL FANTASY VII Steam Edition`에 설치한 시험판의 복원 기록(`JournalPath`)을 요구합니다.

## 원본으로 복원하기

게임과 런처를 종료하고, 이번 버전의 `InstallPatch.exe`에서 같은 게임 폴더를 선택한 뒤 **복원**을 누르세요. 복원에 필요한 원본은 게임 폴더의 `KoreanPatch2026Independent\Backups`에 있으므로 복원이 끝날 때까지 보관하세요.

## 검증 범위

배포 시 Steam·GOG 두 판본의 대상 파일을 대조하고 모의 게임 폴더에서 설치·복원을 점검했습니다. 실제 플레이에서의 2배속 진행 속도, GOG판 부스트 메뉴 동작, 장시간 플레이 안정성은 추가 확인이 필요합니다. [배포 검증 결과](배포_검증결과.json) · [배포판 설치 안내](설치안내_먼저읽기.md)
