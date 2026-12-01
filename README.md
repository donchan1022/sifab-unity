# SI:FAB Unity 3D 관제

반도체 FAB의 설비, 레일과 천장 이송 차량(OHT)을 시뮬레이터 데이터로 재현하는 Unity 프로젝트입니다. 내장 Replay에는 설비 1,098대, 방향성 레일 3,424개, OHT 200대와 30분 분량의 이벤트가 들어 있습니다.

## Windows에서 바로 실행

1. GitHub [릴리스](https://github.com/donchan1022/sifab-unity/releases/latest)에서 `SI-FAB_Unity_Windows_x64.zip`을 내려받고 전체를 풉니다.
2. 64비트 Windows에서 `FAB-Presentation.exe`를 엽니다. 실행 파일은 `FAB-Presentation_Data`, `UnityPlayer.dll`, `MonoBleedingEdge`, `D3D12`와 같은 위치에 둡니다.
3. 하단에 `RECORDED SIMULATOR`가 표시되면 `PLAY`를 눌러 내장 Replay를 재생합니다. 내장 Replay는 팀 서버 연결이나 Unity Editor 설치 없이 사용할 수 있습니다.

## Unity Editor에서 실행과 빌드

1. GitHub **Code → Download ZIP**으로 소스를 내려받거나 저장소를 복제합니다.
2. Unity Hub에서 Unity **6000.3.22f1**을 설치합니다. [Unity Editor 다운로드 아카이브](https://unity.com/releases/editor/archive)
3. Hub에 `Assets`, `Packages`, `ProjectSettings`가 들어 있는 프로젝트 폴더를 추가해서 엽니다. 처음 가져오기와 패키지 설치가 끝날 때까지 기다립니다. [Unity Hub 프로젝트 안내](https://docs.unity.com/en-us/hub/projects)
4. Project 창에서 `Assets/Scenes/SampleScene.unity`를 열고 **Play**를 누릅니다. Game 뷰를 클릭해 조작합니다.
5. 직접 빌드하려면 **File → Build Profiles**에서 플랫폼을 선택하고 `SampleScene`이 활성화되어 있는지 확인합니다. Windows는 x86-64를 선택합니다. WebGL은 Unity Hub의 **WebGL Build Support** 모듈을 설치하고 빌드 결과를 HTTP로 엽니다. [Unity Build Profiles 문서](https://docs.unity.com/en-us/engine/6000.3/manual/building-and-publishing/build-settings/build-profiles)

## 관제 화면 조작

| 조작 | 결과 |
| --- | --- |
| 지도에서 왼쪽 클릭 | 설비 또는 OHT를 선택하고 상세 패널을 엽니다. |
| 오버뷰에서 왼쪽 드래그, 오른쪽 드래그, 마우스 휠 | 각각 지도 이동, 카메라 회전, 확대·축소를 합니다. |
| `OVERVIEW` 또는 Esc | 오버뷰로 돌아갑니다. |
| `HOLOGRAM` / `CLEANROOM` | 홀로그램과 클린룸 표현을 전환합니다. |
| `DEMO FAULT`, `FAULT FOCUS`, `OHT ONLY` | 기록의 고장 지점으로 이동하거나 고장 대상·OHT를 강조합니다. `PREV` / `NEXT`로 대상을 넘길 수 있습니다. |
| `PLAY`, `1×` / `10×` / `30×`, 타임라인 | 내장 Replay를 재생·일시정지하고 배속과 시점을 조절합니다. |
| F10 / Esc | 자동 카메라 투어를 시작하고 이전 관제 화면으로 복귀합니다. |

## 저장소 구성

| 경로 | 내용 |
| --- | --- |
| `Assets/` | C# 코드, 씬, 셰이더, WebGL 연동 자산 및 내장 Replay. Unity 참조를 유지하는 `.meta` 포함 |
| `Packages/`, `ProjectSettings/` | 패키지 버전 및 Unity 프로젝트 설정 |
| `Tools/` | 로컬 시뮬레이터와 팀 연동용 브리지 코드, WebGL 호스트 예시 |
| [기술 설명과 데이터 연동](Documentation/TECHNICAL_GUIDE.md) | 주요 소스, 내장 Replay와 Live 데이터 흐름, 연동에 필요한 외부 구성 |

실행본은 소스와 동일한 관제 씬 및 C# 코드를 사용한 기존 빌드입니다. 렌더링과 Player 설정 일부는 당시 빌드 설정을 사용합니다. 배포용 사본의 Unity Cloud 연결 식별자와 로컬 디버그 경로를 정리했습니다.

## 확인한 항목

- Unity 6000.3.22f1의 컴파일러와 로컬 패키지 참조로 런타임·Editor C# 파일 16개를 컴파일했습니다. 씬과 `.meta` 참조, 패키지 버전, 내장 데이터 수량도 대조했습니다.
- Windows 실행본을 시작해 내장 Replay의 설비 1,098대, 레일 3,424개, OHT 200대 초기 로딩을 확인했습니다.
- Unity Editor에서 빈 캐시로 처음 가져오는 검사는 로컬 라이선스 초기화 단계에서 끝나지 않았습니다. 팀 Live 접속도 이번 제출 검증에서 미확인입니다.

## 실행 범위

저장소에서 내장 Replay를 재현할 수 있습니다. 실시간 모드에는 [기술 설명](Documentation/TECHNICAL_GUIDE.md)의 외부 연결이 필요합니다.
