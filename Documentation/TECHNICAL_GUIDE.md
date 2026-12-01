# SI:FAB Unity 기술 설명과 데이터 연동

## Unity 구성

Unity 6000.3.22f1에서 C#, URP 17.3.0, Cinemachine 3.1.7, Input System 1.20.0 및 UI Toolkit을 사용합니다. 실행 씬은 `Assets/Scenes/SampleScene.unity`입니다.

| 기능 | 구현 위치와 역할 |
| --- | --- |
| FAB 초기화와 3D 생성 | `Assets/OHTFab/Runtime/FabBootstrap.cs`가 실행 씬을 초기화합니다. `FabSceneBuilder.cs`와 `FabVisualLibrary.cs`가 레이아웃에서 설비·방향성 레일·OHT를 생성합니다. |
| OHT 위치와 상태 | `FabReplayEngine.cs`가 시뮬레이터 시각과 차량 프레임을 대조해 레일상의 위치를 계산하고 상태 및 이벤트를 갱신합니다. |
| 관제와 선택 | `FabBootstrap.cs`가 카메라 조작, 설비·차량 선택, 클린룸/홀로그램 전환과 고장·OHT 필터를 처리합니다. `FabHud.cs`와 `HudStyles.uss`가 상세 패널, 상태 요약, 검색, 이벤트 이력과 재생 조작을 구성합니다. 고장·OHT 강조는 3D 표현에 적용됩니다. |
| 카메라 투어 | `FabCinematicDemoController.cs`, `FabDemoBridge.cs`, `FabPresentationFlight.cs`가 F10으로 시작하는 투어와 종료 시 관제 상태 복귀를 처리합니다. 씬의 `OHT_FAB_Runtime`에서 Quick Tour(35초)와 Narrated Flyover(105초)의 장면을 편집할 수 있습니다. |
| 데이터 연결 | `FabLiveFeed.cs`가 HTTP의 확인된 시뮬레이터 이동 구간을 읽습니다. `FabWebInterop.cs`, `FabWebInterop.jslib`, `Tools/Web/index.html`이 WebGL과 같은 출처의 웹 호스트 사이에서 선택과 재생 상태를 전달합니다. |

이 문서의 경로는 저장소 루트를 기준으로 합니다.

## 내장 Replay

`Assets/OHTFab/Resources/OHTFab/`의 시뮬레이터 출력으로 독립 실행합니다. 기준 실행 ID는 `oht-mvp-seed7`이며 시뮬레이션 시간은 1,800초, 이벤트는 2,902건입니다.

| 파일 | 데이터 |
| --- | --- |
| `fab_layout.json` | 장비 1,098대, 방향성 레일 3,424개, 차량 200대의 배치와 초기 데이터 |
| `fab_replay.json` | 차량별 기록 프레임, 이동 구간과 상태 |
| `fab_events.json` | 시뮬레이션 시각과 순번을 갖는 제조·물류 이벤트, 정비·배송 요약 |
| `source_validation.json` | 시뮬레이터 원본 커밋, 입력 해시, 데이터 수량과 검증 표본 |

레이아웃의 노드 좌표와 레일 방향을 기준으로 배치합니다. 재생 시 차량별 프레임을 시뮬레이션 시간(μs)으로 찾고, 이동 구간을 따라 레일 오프셋(μm)을 계산해 3D 위치로 변환합니다.

## 선택 사항인 실시간 연동

### 로컬 시뮬레이터

`Tools/fab-live.mjs`가 호환되는 OHT Observatory의 시뮬레이터를 실행하고, 확인된 시간·이동 구간을 `http://127.0.0.1:8788/oht-live`로 제공합니다. Unity에서 **LIVE SIM**을 눌러 연결하고 **REPLAY**로 내장 재생에 복귀합니다.

이 경로에는 외부 OHT Observatory 작업 폴더와 설치된 Node 의존성, Node.js, Python 및 시뮬레이터의 Python 의존성(`openpyxl` 포함)이 필요합니다. 브리지는 Observatory 설정의 실행 ID와 시뮬레이터 커밋을 내장 레이아웃과 대조합니다. 조건이 충족되면 PowerShell에서 저장소 루트를 기준으로 실행합니다. 경로는 해당 환경의 Observatory 폴더로 바꿉니다.

```powershell
node .\Tools\fab-live.mjs --observatory "C:\path\to\oht-observatory" --port 8788 --rate 1
```

브리지는 `--rate 1`과 `--rate 60`을 지원합니다. WebGL과 로컬 브리지를 같은 주소에서 열려면 WebGL 빌드 폴더의 경로를 `--web-root`로 함께 전달합니다.

### 팀 웹과 Kafka

- 팀 웹의 WebGL 임베드에서는 `embed=1`과 `history_id`를 사용합니다. `layout=team`인 경우 `/api/oht-3d/v1/layout?history_id=…`로 배치를 조회합니다. Unity는 `/api/oht-3d/v1/live?history_id=…`의 확인된 이동 구간을 읽으며, 표시 시각은 수신이 확인된 시뮬레이션 시각까지 진행합니다.
- 포함한 `Tools/fab-kafka.mjs`와 `Tools/fab-kafka.py`는 팀 Kafka 원본 이벤트를 읽고 이력, 토폴로지, 순번과 입력 해시를 검사합니다. 기본 토픽은 `fab.source.v1`입니다. 팀 WebGL용 레이아웃 제공과 운영 배포는 팀 인프라에서 구성합니다.
- 별도의 `/api/operations/v1/` 연동은 팀 API의 최신 상태 스냅샷을 표시합니다. 기본 씬에서는 해당 조회가 꺼져 있습니다. 필요한 경우 `FabBootstrap`의 API 상태 조회 옵션에 팀 API 주소와 유효한 이력 ID를 지정합니다.

팀 연동에는 팀 웹 호스트, 일치하는 이력/토폴로지와 팀 서버 접근이 필요합니다. 연동 흐름은 제출 시점의 Unity 코드와 브리지 소스를 기준으로 정리했습니다.
