# Valheim 호환성 기록

## 건축 카메라 예외 복원과 미수령 청사진 복구 (2026-11-21)

- 건축 카메라의 조준·상태 표시·복사·철거는 호출마다 원래 눈 Transform과 좌표를 보관한다.
  정상 Postfix가 복원한 뒤에는 Finalizer가 다시 쓰지 않는다. Postfix에 도달하기 전 예외가 나면
  Finalizer가 좌표를 복원하며 원래 예외는 호출자에게 전달된다.
- 패치된 호스트 또는 복구 기능을 협상한 서버·클라이언트에서 새 구매를 하면 서버가 미수령 영수증을 보관한다.
  판매자 정산과 함께 예약을 기록하고 상자 대금 회수에 성공한 뒤 수령 가능 상태를 저장한다.
  월드·캐릭터·플랫폼별 미수령 64건에 도달하면 다음 결제 전에 중단한다. 기존 형식 1 카탈로그는 읽을 수 있고,
  첫 영수증을 저장하면 형식 2가 된다. 형식 2를 사용하는 상점에는 이 패치가 적용된 서버가 필요하다.
- 구매자의 파일 쓰기가 실패하면 같은 세션, 재접속 또는 상점을 다시 열 때 서버에서 재전달한다.
  상점 알림 설정과 독립적으로 작동한다. 매물을 내리거나 만료·고아 파일을 정리할 때도 미수령 원본은 보존한다.
  구매 파일을 원자적으로 만든 뒤 수령을 확인하며, 확인 응답 유실로 재전달되면 파일의 영수증 표식을 확인한다.
  패치 전 거래나 구형 상대와의 거래에는 소급할 영수증이 없다.
- 클라이언트 저장 실패와 서버 전원 장애는 복구 조건이 다르다. 서버가 상자 대금을 회수한 직후
  결제 완료 기록을 디스크에 쓰기 전에 비정상 종료하면 예약만 남을 수 있다.
  증빙이 불확실한 예약은 자동 지급하지 않으며 운영자가 거래와 상자 기록을 대조해야 한다.

## 구조 검토와 기능 보존 리팩터링 (2026-11-21)

실제 `main`에서 시작했다. 시작 HEAD는 `be76835`, 기존 CraftFrom 재료 연동·구매
인계 작업을 보존한 기준 커밋은 `bee33a7`이다. 기존 변경의 Debug 빌드·자동 회귀
검사·probe 컴파일을 먼저 통과시킨 뒤 구조 개선을 별도 커밋으로 진행했다.
`diagnostics/`와 과거 생성 보고 `tests/verification-cfc-20261107.json`은 커밋하지 않았다.

### 빌드와 검토 범위

- 제품 솔루션은 .NET Framework 4.8 / AnyCPU의 `Homestead.csproj` 하나다.
  `HomesteadPlugin : BaseUnityPlugin`이 진입점인 일반 플러그인이며 프리로더 패처가 아니다.
- 설정 facade의 키·기본값·ServerSync 구분, 샘플 4개·영한 번역 리소스,
  명시적인 초기화·종료·세션 reset 순서를 유지했다. 선택적 연동은 BepInDependency뿐
  아니라 런타임 reflection 탐색도 있으므로 직접 참조 유무로 삭제하지 않았다.
- 기존 컴파일 전용 publicizer는 원본 3개 게임 DLL에서 `obj`의 참조 사본만 만든다.
  `ILRepack`은 제품 DLL에 고정 `Libs/ServerSync.dll`과 YamlDotNet 16.3.0을 병합한다.
  이 경로와 기존 비공개 접근 방식은 바꾸지 않았고 새 비공개 게임 접근도 추가하지 않았다.
- 현재 설치본과 보존된 원본을 대조한 대상은 Windows x64 Valheim **1.0.21**이다.
  client build 26249040 / assembly SHA256 `9F959C0396EC4240D47FCBE5D0D062C428CC627244506DB5EA567F9D77B2B769`,
  dedicated build 26266951 / SHA256 `648F3F8ED7B44C3D3CD612ACD782743D9E03AF7E60B7FE72D5827523E95505FD`.
  전역 INDEX와 1.0.20→1.0.21 가이드의 관련 API·저장/전송 유지 범위만 참고했다.
- manifest의 기존 BepInEx package `5.4.2360`을 유지했다. 이번 실행에서 실제 로더는
  **5.4.23.5**였다. 과거 JSON의 5.4.23.6 기록을 현재 실행 증거로 사용하지 않았다.
- 생성물 `bin/obj/artifacts/ZIP`, 외부 라이브러리 내부, 게임 전체 DLL·리소스,
  독립 diagnostics 프로젝트는 구조 변경 대상에서 제외했다. 모든 소스 줄·외부 모드
  조합을 전수 검증한 것은 아니며, 상태 소유권·호출 흐름과 변경 후보를 중심으로 검토했다.

### 구조 판단과 변경

| 영역 | 판단·조치 |
| --- | --- |
| 계획/상점 상자 | 책임이 집중돼 있지만 Unity 인스턴스가 preview·예치·확정·파괴 상태를 소유하므로 전면 분리는 보류. 동일한 활동 감지 상태 전이만 공유했다. |
| escrow·결제·구매 인계 | 적절한 경계. plan/purchase/payout, loaded/unloaded, owner/사용자 권한, frozen/applying 상태는 정책이 달라 유지했다. |
| RPC·payload·파일 저장 | 전송 인증/queue와 codec의 분리는 유지. 같은 파싱 절차만 공유하고 upload/general 제한은 별도 유지했다. catalog 복제·dirty·backup·원자 저장 책임은 분리하지 않았다. |
| UI·HUD·배치·카메라 | 객체 소유권과 기능별 수명에 따른 분리가 적절. 큰 core나 작은 adapter의 크기만으로 합치거나 나누지 않았다. |
| circlet·설정·bootstrap | 기존 partial/facade 경계와 명시적 순서를 유지. 입력 후처리의 실제 중복만 제거했다. |

1. `93ff9d1` — circlet 토글·방향키의 저장→인벤토리 알림→visual→동기화→HUD를
   같은 `Update`의 한 후처리로 모았다. `5de3868`에서 같은 접근 변경을 두 분기에
   적용했던 공동 변경 사례가 근거다. 토글 우선·방향키 단락 평가·무입력 동작은 유지한다.
2. `5392b4f` — blueprint upload/일반 payload의 decode→parse→오류 처리를 private
   helper 하나로 공유했다. `2c80d5f`의 파서 교체가 두 본문을 함께 바꿨던 사례다.
   두 기존 public 메서드와 각 용량 제한, encoding·실패 결과는 유지한다.
3. `1069d82` — 두 상자의 동일한 인벤토리 변화 관찰을 기존 lifecycle 파일에 모았다.
   인스턴스별 bool/int를 nullable signature 하나로 표현한다. `5b1db77`, `81e1463`,
   `bee33a7`의 공동 변경이 근거다. 최초 관찰, null inventory, 예외 시 갱신 순서와
   CraftFrom 성공/rollback 네 reset 지점, 기존 private wrapper와 Touch 호출을 유지한다.

Harmony 대상·순서·반환값·예외 처리, Unity callback, 설정·RPC·저장 형식·권한·결제
정책은 변경하지 않았다. 작은 forwarding/목록 복사 제거는 단독 실익이 작아 보류했다.
새 제품 파일·계층·캐시를 추가하지 않았다. 성능 개선량은 측정하지 않았으며 이번
작업의 실익은 같은 정책의 변경·검토 지점을 줄이는 것이다.

### 검증과 남은 범위

- 기준 및 각 변경의 `dotnet build Homestead.sln -c Debug -p:DeployToGame=true`와
  ILRepack 병합은 경고/오류 0개다. 자동 회귀 검사와 probe 컴파일을 통과했다.
- circlet은 실제 Update 본문을 추출한 격리 자동 검사에서 기존 7개 상태와 7개
  입력 사례를 변경 전후 확인했다. 원본 Unity 입력 장치를 사용한 실행 검사는 아니다.
- payload 경계와 상자 활동 검사를 변경 전후 원본 Unity/Mono 격리 dedicated에서
  실행했다. 최종 **124개 PASS, FAIL 0, COMPLETE**이며 실행 로그에 오류가 없었다.
  이 중 payload 26개는 upload/general·압축/해제 크기·live 설정·encoding·UTF-8을,
  상자 28개는 실제 plan/purchase prefab·ZDO 시각·reset·null·Touch 예외를 검사한다.
- 기존 prefab 등록·내용물 보호·loaded/unloaded price draft 검사도 포함된다.
  근거 보고는 `artifacts/structure-review-20261121/`의 before/after 파일에 보관했다.
- 최종 Debug DLL과 Steam plugins DLL SHA256 일치:
  `73BB9B3ABEE28124AB8011AA3A8BE1151ADCD755EE296C049507B7152D56B5D1`.
  게임 원본 DLL 해시도 그대로다. 모드 버전은 1.3.7을 유지했다.
- 실제 클라이언트 입력/UI, 2인 Steam/PlayFab 접속·재접속, 전체 선택적 모드 조합과
  crash/power-loss 내구성은 이번에 실행하지 않았다. 게임 지원 범위 확대·Release·push는 하지 않았다.

### 별도 결함·정책 검토 후보

- `ZoneBuildCameraPatches`의 네 eye-origin 패치는 Prefix에서 바꾼 위치를 Postfix에서
  복원한다. 원본/다른 패치가 예외를 던질 때 복원이 빠질 가능성은 별도 실패 주입과
  Finalizer 검토 대상이다. 이번 구조 개선에 예외 처리 변경을 섞지 않았다.
- `ZoneBlueprintStoreRpcTransport`의 구매 후 로컬 저장 재시도는 메모리 8건 한도이며
  세션 종료 시 지워진다. 파일 장애가 지속되면 미저장 구매 자료를 잃을 수 있는 기존
  제한이다. 지속 저장·재접속 복구는 새 저장 정책이 필요하므로 별도 작업으로 남겼다.
- CraftFrom 정책 Dispose가 source exclusion까지 없애는지 검토했으나, 현재 외부
  MaterialApi 계약은 프로세스 종료까지 exclusion을 유지하므로 결함으로 판단하지 않았다.

## Area Save의 선택적 Clan 소유권 허용 (2026-10-11, 1.3.3)

기준 `main` / `8db5097`(1.3.2). 기존 세 enum 이름·값·순서와 기본값
`AllCreators`를 유지하고 `OwnedOnly`, `OwnedAndCreatorless`에 같은 Primary Clan의
Leader/Officer/Member를 추가 허용한다. Guest 연결은 허용 근거로 쓰지 않으며 다른
클랜의 Guest여도 원래 Primary 소속은 유효하다. Area Dismantle, 제작자 ZDO,
청사진 저장 형식, Clan 프로젝트는 수정하지 않았다.

- 선택적 BepInEx 의존성과 캐시한 공개 `ClanApi.ResolveWardAuthorization` 메서드를
  사용한다. 이 API의 정책은 Primary 정식 역할만 허용하므로 Area Save에 필요한
  판정과 같다. 클라이언트의 Guest 우선 roster나 온라인 명단을 사용하지 않는다.
- 서버가 요청자 peer의 플랫폼/캐릭터 신원을 확인하고 대표 ZDO의 creator와
  `creatorIndex → World.m_playerHistory`로 제작자를 조회한다. 오프라인 제작자도
  Clan 서버 레지스트리로 판정한다. API/정보/이력 누락은 클랜 추가 허용만 중단한다.
- 미리보기 캐시는 2초, 요청 제한 시간은 5초다. 선택과 저장은 매번 새 조회하며,
  저장에서 제외된 부품은 스냅포인트 수집·소비에서도 제외한다. 세션·플레이어·설정
  변경과 취소, 오래된/중복/비서버 응답을 처리한다. 한 판정의 추가 조회 제작자가
  512명을 넘으면 영역 축소 안내를 표시하고 부분 승인 결과를 저장하지 않는다.
- 현재 원본 Valheim **1.0.17** 메타데이터의 공개 접근을 확인했다. 비공개
  `ZRoutedRpc.GetServerPeerID`를 새 경로에서 직접 호출하지 않고 공개 RPC
  오버로드와 `ZNet.GetServerPeer`를 사용한다. 기존 컴파일용 publicizer/최종 병합
  구성은 유지했으며 원본 DLL은 수정하지 않았다.

### 검증

- 변경 전 기준 Debug 빌드 및 회귀 검사 통과. 최종 Debug 빌드·ILRepack 병합
  경고/오류 0개, `tests/Run-RegressionChecks.ps1`의 7개 검사 그룹 통과.
- 실제 원본 Unity/Mono 격리 로컬 호스트에서 Clan 1.1.4 / API 6과 함께 34개 검사
  통과. 오프라인 역할, Primary+Guest, 플랫폼/캐릭터 불일치, 제작자 이력 누락,
  저장 버튼을 통한 실제 파일 저장, 탈퇴 후 재검사, 원래 제작자 보존을 포함한다.
- 같은 DLL을 사용하는 격리 데디케이트 서버의 Clan 판정 17개 검사 통과.
  Clan 없는 별도 서버와 로컬 호스트에서도 로딩·기존 creator 정책·추가 허용 없음과
  로컬 호스트의 실제 저장 경로를 확인했다.
- 응답 위조·지연·중복·타임아웃·설정 변경·취소·세션 초기화는 실제 게임 런타임에서
  peer/클라이언트 역할을 fixture로 주입하여 검사했다. **두 프로세스 간 실제 접속,
  Steam/PlayFab 멀티플레이, 일반 사용자의 입력/UI 조작, 512명 상한의 실행 검증은
  수행하지 않았다.** 서버 신원 확인 경계는 코드/원본 메타데이터로 검토했다.
- fixture의 초기 프리팹 지정 오류를 수정한 뒤 저장 검사를 재실행해 통과했다.
  최종 Clan 호스트/서버 및 Clan 없는 호스트 BepInEx 로그에 오류가 없었다.
- 최종 Debug DLL과 로컬 plugins DLL SHA-256 일치:
  `5DDB3CB5A43D86B05A40D2FEF103AA9E8DC2C34D5760F426CA9AC9E18A255F6F`.
  위 구현 단계 검증은 버전 1.3.2 작업 DLL로 수행했으며 당시에는
  Release/ZIP/커밋/push를 수행하지 않았다. 이 변경은 1.3.3에 포함된다.

재현 명령(각 실행이 끝난 뒤 해당 fixture의 `probe.txt`와 로그를 확인):

```powershell
dotnet build Homestead.sln -c Debug -p:DeployToGame=true
./tests/Run-RegressionChecks.ps1
dotnet build tests/RuntimeProbe/RuntimeProbe.csproj -c Debug
./tests/Start-RuntimeProbe.ps1 -Role server -ClanOnly -ClanAssemblyPath C:/Users/blizz/RiderProjects/Clan/bin/Debug/Clan.dll
./tests/Start-RuntimeProbe.ps1 -Role client -ClanOnly -ClanAssemblyPath C:/Users/blizz/RiderProjects/Clan/bin/Debug/Clan.dll
./tests/Start-RuntimeProbe.ps1 -Role server -ClanOnly
./tests/Start-RuntimeProbe.ps1 -Role client -ClanOnly
```

Clan 기준 DLL SHA-256:
`5D1C256BB590DC0FFA1DF28E7DE9DC978F8D22F803047D4A2D63A420A783A432`.
클라이언트 원본 assembly_valheim SHA-256:
`25A0A107DCE4D834C44C2B72D0EAFD5CB7793933BDA81816ACCFA1EA9543DACE`.
서버 원본 assembly_valheim SHA-256:
`0DFC7E81436F822121148EFED859BA1E661D58B9484BD45E3B6F33B6DD86BFAD`.

## Homestead 1.3.2 릴리스 검증 (2026-10-09)

`main`의 기준 `e4c2349`(1.3.1) 이후 ZenRedecorate 이동 미리보기 초기화 수정과
해당 회귀 검사를 1.3.2로 묶었다. 플러그인/assembly/manifest 버전과 changelog를
갱신했으며 기존 ServerSync 버전 검사 정책은 유지한다.

- Debug/Release 빌드·최종 DLL 병합 모두 경고/오류 0개. 두 구성의 자동 회귀 검사 통과.
  Release의 Debug 전용 catalog clone 검사만 예정대로 생략했다.
- 이번 **1.3.2 Release DLL**로 원본 Valheim 1.0.17 Unity/Mono 격리 클라이언트에서
  ZenRedecorate 1.5.0 + Infinity Hammer 1.87 병용 27개 검사와 완료를 확인했다.
  실제 이동 API/배치 경로, 이동·취소, 상자/ZDO/내용물 보존, 무게 정책과 도구 전환이
  포함된다. 테스트 경로에서 Unity 오류가 없었으며 Jotunn의 기존 asset 이름 경고
  3개는 남아 있다. 실제 Ctrl+클릭 입력과 원격 멀티플레이는 미검증이다.
- Debug DLL과 로컬 plugins DLL SHA-256 일치:
  `A2CE715948D9232BD2FFF4F18BD8BBEC362114A4E5EE67578D300A6313707955`.
- Release DLL의 assembly version은 `1.3.2.0`, SHA-256은
  `73F7FBA512E693E60A5A97BDF7191E1FA460F4BFCCB484B3D0E355C2432171D8`다.
  Thunderstore/Nexus ZIP 내부 DLL이 이 파일과 일치하며, Thunderstore의 manifest
  버전·BepInEx 5.4.2351 의존성·문서/아이콘/영문 번역 일치와 외부 모드·테스트 DLL
  미포함을 확인했다. 업로더 상태나 사이트 게시 여부는 확인하지 않았다.

## ZenRedecorate 이동 미리보기 초기화 (2026-10-09)

Valheim 1.0.17 원본 DLL과 사용자가 제공한 ZenRedecorate 1.5.0을 분석했다.
Zen DLL SHA-256은 `3508299DC3408507E864DAF111B98AEBB0B4B033243A4B2145E9F20167AB2A5B`다.
실행 의존성은 같은 프로필의 Zen.ModLib 1.14.21과 Jotunn 2.30.2다.
Homestead의 새 의존성으로 추가하거나 배포 DLL에 병합하지 않는다.

Zen은 이동 시작 시 원본 부품을 저장한 다음 `Player.SetupPlacementGhost`를 호출한다.
그동안 `PieceTable.GetSelectedPiece`는 아직 생성되지 않은 이동 고스트를 반환하려고 한다.
Homestead의 `PlayerSetupPlacementGhostPatch.Prefix`가 이 함수를 먼저 호출하면서
수리 모드에서 NullReferenceException이 발생하고 Zen의 이동 상태가 남았다.
수정 전 Debug DLL로 이 호출 스택을 격리 클라이언트에서 재현했다.

해당 prefix의 marker 조회만 `GetSelectedPrefab` → `Piece`로 바꿨다.
이것은 원본 `Player.SetupPlacementGhost`도 사용하는 생성 대상이며, Zen 이동 중에는
고스트 대신 원본 부품을 돌려준다. 이후 Homestead marker의 권한·활성화·정리는 그대로다.
Zen의 운반 중 encumbrance 설정, 이동 권한·거리·RPC와 Homestead 배치 제어는 바꾸지 않는다.

- 기준/수정 Debug 빌드·병합과 기존 자동 회귀 검사 통과. 경고/오류 0개.
- 원본 Valheim 1.0.17 Unity/Mono 격리 클라이언트에서 Zen 병용 27개 검사 및
  `COMPLETE ZenRedecorate`를 확인했다. 수리/일반 부품 선택에서 이동 시작,
  건축 메뉴를 통한 취소, native `TryPlacePiece`를 통한 이동 확정, 같은 상자와 ZDO 유지,
  상자 내용물·개수 보존, 무게 페널티 적용/해제, creator 없는 부품의 기존 거부 정책,
  Homestead Area Save와 일반 부품 간 전환을 검사했다.
- Infinity Hammer 1.87 + Server Devcommands 1.115 + World Edit Commands 1.81을
  추가한 별도 격리 클라이언트에서도 같은 27개 검사와 완료를 확인했다. IH는 선택용
  부품을 복제하므로 일반 부품 선택 복원은 원본과의 객체 동일성이 아닌 prefab 식별자와
  piece 이름으로 검사한다. IH DLL SHA-256:
  `990A9BD7BEA6562024B3094A45249837262AAAAA55510E9BD9511600C135ADB4`.
- 테스트 개발 중 무적 모드에서는 Zen.ModLib의 `AdminUnencumberedGods` 정책이
  무게 페널티를 해제함을 확인해 일반 플레이어 상태로 검사했다. 목재 벽은 명시적으로
  해금하며, creator 거부 검사는 기존 creator를 지울 수 없는 `Piece.SetCreator` 대신
  새 creator 없는 부품을 사용한다. 이 보정은 테스트 코드에만 적용했다.
- 검사 중 Unity 오류가 없었다. Jotunn의 중복 asset 이름 경고 3개는 남아 있으며
  이번 Homestead 수정 대상에 포함하지 않았다.
- 최종 Debug DLL과 로컬 게임 plugins DLL의 SHA-256 일치:
  `DFC4CB856DD655E7A3EC9BCDED68B03A8CFA1D1B57C99A727F05455DDEBEFA49`.
- 실제 키보드 Ctrl+클릭 입력, 데디케이트 서버/원격 멀티플레이, 전체 사용자 모드 구성은
  미검증이다. 검사는 격리 로컬 월드에서 실제 Zen 이동 API와 게임 배치 경로를 호출한다.
  이 Debug 수정 단계에서는 사용자 Gale 프로필 DLL/설정, 모드 버전, Release 산출물을 변경하지 않았다.

격리 실행 재현 명령(기존 사용자 프로필·월드·설정은 수정하지 않음):

```powershell
dotnet build Homestead.sln -c Debug -p:DeployToGame=true
dotnet build tests/RuntimeProbe/RuntimeProbe.csproj -c Debug
./tests/Run-RegressionChecks.ps1
./tests/Start-RuntimeProbe.ps1 -Role client -ZenRedecorateOnly `
  -ZenRedecorateAssemblyPath '<프로필>/BepInEx/plugins/ZenDragon-ZenRedecorate/ZenRedecorate.dll'
# 같은 시나리오에 Infinity Hammer를 추가하려면 같은 프로필의 DLL을 지정:
# -InfinityHammerAssemblyPath '<프로필>/BepInEx/plugins/JereKuusela-Infinity_Hammer/InfinityHammer.dll'
```

## Homestead 1.3.1 릴리스 검증 (2026-10-08)

`main`의 기준 `e7af05f`(1.3.0) 이후 이 대화에서 구현한 변경을 1.3.1로 묶었다.
`Position Control Priority`는 기본값 `Homestead`를 유지하고 Order를 1010으로
올려 Placement Controls에서 격자·위치·회전 설정보다 먼저 표시한다.

- Debug/Release 빌드·최종 DLL 병합 모두 경고/오류 0개. 두 구성의 자동 회귀 검사 통과.
  Release에서는 Debug 전용 catalog clone 검사만 예정대로 생략했다.
- 원본 Valheim 1.0.17 Unity/Mono 격리 클라이언트에서 이번 **1.3.1 Debug DLL**로
  IH 병용 검사 106개 및 `COMPLETE Infinity Hammer`를 확인했다. 새 기본값,
  양방향 우선순위 전환, 특수 도구 경계, HUD/격자, 실제 부품 배치/ZDO 회전과
  종료 정리가 포함된다. 실행·종료 로그에 BepInEx 오류/경고가 없었다.
- Debug DLL과 로컬 plugins DLL SHA-256 일치:
  `AE0A5C3BDF4C4C8D78374913A22226D8585DE619BB364F390D4F2305166D82E7`.
- Release DLL의 assembly version은 `1.3.1.0`, SHA-256은
  `72C9D5465E66059A6F605B45DC63DAF3F8F27CD027A7FBD28BB3FCD29F788CFA`다.
  Thunderstore/Nexus ZIP 내부 DLL이 이 파일과 일치한다. Thunderstore의 manifest 버전,
  BepInEx 5.4.2351 의존성, README/changelog/아이콘/영문 번역의 원본 일치와
  외부 모드·테스트 DLL 미포함을 확인했다.
- Release DLL로 게임 실행, 실제 키보드/컨트롤러 입력, 원격 멀티플레이와
  사이트 게시 여부는 이번 검증 범위에 포함하지 않았다.

## 위치 조정 우선순위 기본값 변경 (2026-10-08)

사용자 요청에 따라 `Position Control Priority`의 기본값을 `Homestead`로 변경했다.
기존 설정 파일에 저장된 값은 유지하며, enum 값·설정 키·동작·동기화 범위는 그대로다.
설정 설명과 README를 맞추고, 런타임 검사는 새 기본값을 확인한 뒤 IH 시나리오에서
`InfinityHammer`를 명시적으로 선택하도록 수정했다.

- Debug 빌드·병합과 기존 자동 회귀 검사 통과. 런타임 검사 프로젝트도 컴파일 성공.
- 로컬 plugins DLL 갱신 및 SHA-256 일치:
  `071603BE70731774915522C4ED4A953F8D6E107264FA9C77A7ABD228CB732D16`.
- 이번 기본값 변경 후 실제 게임 실행은 반복하지 않았다. 아래 실행 검증은 기본값
  변경 전 결과이며, 두 우선순위 모드의 동작을 모두 포함한다.

## Infinity Hammer 위치 조정 우선순위 (2026-10-08)

기존 미릴리스 변경을 보존하고 `04 - Placement Controls / Position Control Priority`를
추가했다. 도입 당시 기본값 `InfinityHammer`는 이전 위임 동작을 유지했다. 클라이언트 전용 설정이며
`Homestead`로 바꾸면 일반 망치 부품의 위치 이동·XYZ HUD·격자를 Homestead가 처리한다.
IH 위치 적용과 이동/고정 명령은 이 배치 문맥에서 차단한다. `Position Adjust = Off`여도
IH로 제어권을 자동 반환하지 않으며, 청사진/영역 도구의 기존 제어와 회전 정책은 유지한다.
설정 변경은 플레이 중 반영하고 IH 자체 설정·오프셋·고정 위치는 덮어쓰지 않는다.
따라서 IH 우선으로 복귀하면 보존된 위치 상태가 다시 적용될 수 있다. IH의 원래
`Unfreeze` 정리 경로는 유지한다. 지원되는 IH가 없으면 기존 Homestead 동작을 사용한다.

- 기준/수정 Debug 빌드·병합 성공, 경고/오류 0개. 자동 회귀 검사와 diff 검사 통과.
- 원본 Valheim **1.0.17** Unity/Mono 격리 클라이언트에서 IH 1.87 병용 **106개 검사**와
  `COMPLETE Infinity Hammer`, 단독 회전 **42개 검사**와 `COMPLETE rotation`을 확인했다.
  양방향 live 전환, 각 모드의 이동 간격과 중복 적용 방지, IH 상태 보존, HUD/key hint,
  격자 중지/복귀, Position Adjust off, 배치 밖의 IH 명령, 특수 도구 경계,
  회전·복사·실제 부품/ZDO 회전 및 패치 정리를 검사했다. 최종 실행에 Unity 오류가 없었다.
- 중간 회귀 검사는 재사용한 테스트 월드에 남은 벽을 조준해 실패했다. 충돌 대상이
  현재 고스트가 아닌 기존 `woodwall(Clone)`임을 확인했다. 회전/IH 테스트는 매 실행
  별도 월드를 사용하고 바닥 Raycast의 실제 Collider까지 확인하도록 보완한 뒤 통과했다.
  모드의 회전 동작은 이번 작업에서 변경하지 않았다.
- 최종 DLL과 로컬 게임 plugins DLL의 SHA-256 일치:
  `4AAF139A8C7BCB7DF06390054AF26B33BF6763F4E173139CA512721C04182C3B`.
- 입력은 자동 호출/주입으로 검사했다. 실제 키보드·컨트롤러 조작과 원격 멀티플레이는
  미검증이다. 버전·Release·커밋·push는 변경하지 않았다. 재현 명령과 외부 DLL의
  출처/해시는 아래 기존 배치 설정 정리 기록을 따른다.

## Build Camera 도구 blacklist (2026-10-08)

이전 배치 설정/IH 미릴리스 변경을 보존한 추가 구현이다.
`05 - Build Camera / Build Camera Tool Blacklist`의 기본값은 `Hoe, Cultivator`이며,
기존 카메라 조건과 동일하게 ServerSync 설정으로 등록한다. 실제 아이템 프리팹 이름을
대소문자 구분 없이 완전 일치로 비교한다. 빈 목록은 어떤 건축 도구도 제외하지 않는다.
이름 추측으로 추가 모드 망치를 제한하지 않으며, 건축 목록이 없는 아이템은 여전히 사용할 수 없다.

공통 도구 판정을 직접 진입·현재 세션 종료·HUD·key hint에 적용했다. 핫바 처리 후에도
다시 확인하여 차단 도구의 배치 처리 전에 카메라를 종료하고 원래 건축 거리를 복원한다.
HUD의 카메라 도움말은 기존 조건 조회 주기를 기다리지 않고 숨긴다. Grid Snap과
다른 도구 기능은 유지한다. 파싱한 목록은 설정값 변경 시 갱신하고, 현재 도구의
프리팹 이름 캐시는 도구 변경/세션 초기화에 맞춰 갱신·해제한다.

- 기준/수정 Debug 빌드·병합 성공, 경고/오류 0개. 자동 회귀 검사 통과.
- 원본 Valheim **1.0.17** 격리 클라이언트의 `-CameraTooltipOnly` 실행에서
  `COMPLETE camera tooltip`과 정상 종료를 확인했다. 기본 두 도구 차단, 직접 진입,
  live 변경/빈 목록/공백/중복/대소문자/부분 이름 불일치, 임의 모드 프리팹 식별자,
  같은 프레임의 도구 교체·배치 호출 차단·거리 복구, HUD/key hint와 재배기 격자 및
  기존 작업대/편안함 조건을 검사했다. 최종 실행 로그에 오류·경고가 없었다.
- 이번 최종 DLL과 로컬 plugins DLL의 SHA-256 일치:
  `5FC42B93727856C1B7D29E0373811C59627BD1BFB38D20C05B4F6E0ACEA227AD`.
- 도구 교체는 실제 장착 API를 테스트 입력으로 호출했다. 실제 키보드/컨트롤러 조작,
  여러 모드 망치 각각의 실행 및 원격 ServerSync 접속 검증은 하지 않았다.
  버전·Release·커밋·push는 변경하지 않았다.

## 배치 설정 정리 / Infinity Hammer 위치 조정 (2026-10-08)

기준 `main` / `e7af05f`, Homestead 1.3.0 이후의 미릴리스 변경이다. 숫자형
`X Axis Rotation`/`Z Axis Rotation` 설정만 제거했으며 임시 X/Z 회전·복사·초기화와
ComfyGizmo 우선권은 유지한다. 설정 표시 순서는 격자→위치→회전으로 지정했다.

제공된 원본 Infinity Hammer **1.87**의 `Position` 필드와 정확한 메서드 오버로드를
확인했다. DLL SHA-256은 `990A9BD7BEA6562024B3094A45249837262AAAAA55510E9BD9511600C135ADB4`다.
일반 망치 위치는 IH에 맡기고 Homestead 도구·청사진·상점 미리보기에서는 IH 위치
적용과 이동/고정 명령을 막는다. IH 설정·오프셋을 직접 덮어쓰지 않으며 `Unfreeze`는
원래 정리 경로를 유지한다. 필드 접근자는 초기화 때 캐시하고 종료 시 패치를 해제한다.
일반 부품에 IH 오프셋/위치 고정이 있으면 Homestead 격자만 일시 중지하고 HUD에 표시한다.

### 이번 검증

- Debug 빌드·최종 DLL 병합·자동 회귀 검사 통과, 빌드 경고/오류 0개.
- 설치된 원본 Unity/Mono **Valheim 1.0.17** 격리 클라이언트에서 단독 회전,
  IH 1.87 + Server Devcommands 1.115 + World Edit Commands 1.80,
  ComfyGizmo 1.16.0 조합을 각각 실행했다. 원본 `assembly_valheim.dll` 해시는
  `25A0A107DCE4D834C44C2B72D0EAFD5CB7793933BDA81816ACCFA1EA9543DACE`다.
  전역의 기존 1.0.16 분석 자료와 현재 설치본을 구분하며 전체 버전 대응 검토로 확대하지 않았다.
- IH 실행은 86개 검사와 `COMPLETE Infinity Hammer`, 단독/Gizmo 실행은 각각
  `COMPLETE rotation`을 확인했다. 실제 원본 메서드 호출로 이중 이동 방지,
  격자 중지/복귀, 특수 도구의 IH 상태 보존, 선택 첫 프레임, HUD 렌더링과 패치 정리를 검증했다.
  단독 및 IH 병용에서 X/Z·Y 회전, 복사·초기화, 실제 부품 배치/ZDO 회전도 확인했다.
- 최종 Debug DLL과 로컬 게임 plugins DLL의 SHA-256 일치:
  `728D36BA771F59D55F95D5D5371C09DC33B9FC43A1973B960553E70064621415`.
- 중간 테스트의 같은 프레임 연속 도구 활성/비활성 직후 종료에서 세션 정리 경고가
  한 번 기록되었다. 최종 전체 실행과 정상 종료에서는 재현되지 않았다. 스택 없는
  종료 경고의 원인을 확정하거나 별도 HUD 수명주기 수정을 섞지 않았다.

재현은 기존 `Start-RuntimeProbe.ps1 -Role client -RotationOnly` 및
`-RotationOnly -GizmoAssemblyPath <DLL>`을 사용한다. IH 검사는
`-InfinityHammerOnly -InfinityHammerAssemblyPath <DLL>`이며 같은 프로필의 두 필수
의존 DLL도 격리 폴더로 복사한다. 테스트 전 `tests/RuntimeProbe/RuntimeProbe.csproj`를
Debug 빌드한다. 보고서는 `artifacts/runtime-rotation-client`,
`runtime-rotation-gizmo-client`, `runtime-infinityhammer-client` 아래에 있다.

입력은 자동화된 호출/입력 주입이며 실제 키보드·컨트롤러 조작, 데디케이트 접속과
멀티플레이는 이번에 검증하지 않았다. 생성물·외부 모드 코드는 수정하거나 배포하지 않았다.
버전 변경·Release ZIP 생성·커밋·push는 수행하지 않았다.

## 1.0.12 → 1.0.14 (2026-09-17)

기준: `main` / `40fd385` (Homestead 1.2.16), 작업 시작 시 변경 없음. 클라이언트
Steam build **25364265**, 데디케이트 **25364309** 원본을 사용했다. 설치된
`assembly_valheim`, `assembly_utils`, `assembly_guiutils`의 SHA-256을 양쪽
1.0.14 전역 스냅샷과 대조했다. 아래 1.0.7 검토는 과거 기록으로 보존한다.

### 필요한 대응

- **건축 카메라 재빌드:** 기존 Release DLL은 `ZInput.GetJoyLeftStickX/Y(bool)`와
  `GetJoyRightStickX/Y(bool)`를 호출한다. 1.0.14에는 네 bool 오버로드가 없다.
  `ZoneBuildCamera`의 인자 없는 C# 호출은 그대로 두고 새 게임 DLL로 재컴파일했다.
  최종 Debug DLL은 네 인자 없는 메서드를 호출한다. 입력 방향·감도 정책은 변경하지 않았다.
- **반환 재료 소실 방지:** `ZoneMaterialEscrow.GiveOrDropItem`의 `CanAddItem` 성공을
  실제 추가 성공으로 간주하던 처리를 수정했다. 1.0.14의 `AddItem`은 `m_cheated`가
  다른 스택에 합치지 않지만 `CanAddItem`의 공간 계산은 이를 구분하지 않는다.
  원본 런타임에서 변경 전 수량 소실을 재현했다. 이제 `AddItem` 실패 시 실제 남은
  `item.m_stack`만 드롭하여 부분 병합 후에도 수량·반환 아이템 메타데이터를 보존한다.
  기존 품질 불일치에서도 발생할 수 있었던 실패 무시 문제가 새 치트 스택 분리로 확대된 경우다.
- **격리 서버 검사:** 설치본 `steam_appid.txt`의 896660 때문에 `Invalid APPID`로
  종료되는 문제를 확인했다. 테스트 실행기는 격리 사본에만 게임 App ID 892970을
  기록한다. 실제 서버 설치본은 수정하지 않았다.

### 검토 범위와 유지한 계약

`Plugin.cs`의 BepInEx 플러그인, 선택적 연동 선언, `Homestead.csproj`의 리소스와
Debug 복사/Release 패키징 경로, `GameReferences.targets` 및 최종 ILRepack 입력을
확인했다. 고정 ServerSync `valheim-1.0.7-r1`과 YamlDotNet의 기존 병합을 유지한다.
원본 분석과 `obj` 안의 기존 publicizer 컴파일 사본을 구분했으며 설정을 일괄 교체하지 않았다.

최종 병합 DLL의 게임 3개 어셈블리에 대한 MemberRef 544개를 클라이언트·서버 원본에서
각각 해석하여 누락 0개를 확인했다. 이것만으로 모든 비공개 접근이나 간접 호출의 실행을
보장하지 않으므로 아래 Mono/Unity 실행 검사도 수행했다.
Harmony 대상·리플렉션 검색과 1.0.14 변경점의 교집합을 검토했다. 핫바 분기를 가정하는
transpiler는 없고, 기존 배치 회전 transpiler의 대상 및 70개 패치 설치를 실행에서 확인했다.
지형 지지대 생성은 실제 수정 대상 compiler가 없을 때만 기존 생성 경로를 사용하며,
게임의 이웃 paint 조회를 옛 생성 방식으로 되돌리지 않는다. owner·권한·롤백 검사는 유지한다.

설정 키/기본값, RPC·저장 형식, creator/관리자 정책, 재료 에스크로와 거래 정책은 변경하지 않았다.
에스크로가 개별 아이템 메타데이터 대신 재료별 수량을 보관하는 기존 정책은 이번 수정과
별개이며, 전체 거래의 치트 출처 보존을 새로 보장하는 패치가 아니다.
다른 모드의 소스·라이브러리 업데이트, 리소스 전체 추출과 셰이더 의미 분석은 제외했다.

### 검증

- 기준/수정 후 `dotnet build Homestead.csproj -c Debug -p:DeployToGame=true` 성공,
  경고/오류 0개. 병합 후 plugins의 Homestead.dll과 출력 DLL SHA-256 일치.
- `pwsh -NoProfile -File tests/Run-RegressionChecks.ps1` 통과.
- 원본 1.0.14 Unity/Mono 격리 클라이언트에서 수정 전 치트 표시 불일치 반환 실패를 재현.
  수정 후 치트 표시 불일치, 부분 병합, 정상 병합, 공간 없음의 네 수량/메타데이터 검사 통과.
- 격리 클라이언트 로컬 월드: Harmony 70개 대상, 네 상자 프리팹, 내용물 보호,
  Homestead 탭 격리, 상점/가격 UI, 배치 모드 배타성, 휠 줌 차단, 아이콘과 UI 정리 검사 완료.
- 격리 데디케이트: App ID 교정 후 월드 로드, Harmony 70개 대상, 프리팹/ZDO,
  미로드 상자·진열대 보호 검사 완료. 두 보고서 모두 `COMPLETE` 확인.
- 실제 플레이어 간 접속/거래, 2인 owner 이전, 크로스플레이, 접속 종료·재접속,
  실제 게임패드 입력/감도, 지형 경계 변경 및 선택적 모드 조합은 **미검증**.

검토 기준은 1.2.16이었으며, 확인된 대응과 후속 접근 제어 변경은 1.2.17에 포함했다.
게임 DLL로 다시 컴파일했으므로 이 Debug DLL의 구 게임 실행 호환성을 보장하지 않는다.

전역 근거: `C:/Users/blizz/.codex/references/valheim/comparisons/1.0.12--1.0.14-windows-x64/mods/Homestead-1.2.16/`.

## Valheim 1.0.7 / Jotunn 제거 패치

2026-09-11, Homestead 1.2.13 기준.

## 대상과 근거

- Windows x64 클라이언트 Steam build **25185596**, 데디케이트 서버 build **25185644**, 게임 **1.0.7**.
- BepInExPack **5.4.2350**. 런타임 검사에는 BepInEx 5.4.23.5, HarmonyX 2.9.0.0 및 설치된 원본 Unity/게임 DLL을 사용했다.
- 비교 기준: Homestead commit `8e6565abd217a021c032a413a0b1be005682a277`, Valheim 0.221.12 및 Jotunn 2.29.2.
- 원본 스냅샷: `C:/Users/blizz/.codex/references/valheim/snapshots/client-b25185596-windows-x64-20260909T131109Z` 및 `dedicated-server-b25185644-windows-x64-20260909T131109Z`.
- 분석 기록: `C:/Users/blizz/.codex/references/valheim/comparisons/0.221.12--1.0.7-windows-x64/mods/Homestead-1.2.11/REVIEW.md`, `JOTUNN-REMOVAL.md`. 이 두 문서는 패치 전 영향 분석이다.

0.221.x 실행 지원이나 Homestead 자체의 구 게임 데이터 마이그레이션을 추가하지 않았다.

## 변경한 책임

| 영역 | 구현과 보존 범위 |
| --- | --- |
| 의존성 | 프로젝트의 Jotunn DLL 참조, BepInDependency, manifest 의존성을 제거했다. Jotunn을 사용하는 다른 모드나 설치된 Jotunn DLL은 변경하지 않는다. |
| 프리팹 | `HomesteadPrefabs`가 소유한 네트워크 상자 네 종류만 등록한다. 비활성 부모에서 복제하여 템플릿의 Awake/ZDO 생성을 막고, ZNetScene.Awake 후 등록한다. 기존 이름·해시를 유지하며 월드 변경 시 재등록하고 해시 충돌은 거부한다. |
| 건축 메뉴 | 기존 PieceTable 삽입 경로를 사용하며 불필요해진 Jotunn 등록 상태를 삭제했다. 새 BuildUi에 IPieceList와 탭 하나를 붙이고 네이티브 버튼 풀·선택·호버 경로를 사용한다. 수리 버튼을 유지하고 망치 이외의 도구에서는 탭을 숨긴다. |
| 번역 | 기존 YAML 파서·키·외부 번역 우선순위를 유지하고 Localization.SetupLanguage 후 영어 fallback 및 선택 언어를 적용한다. |
| 창과 입력 | `HomesteadUi`는 실제 사용하는 네 가지 컨트롤만 만든다. 게임 폰트·스프라이트·재질을 사용하고 기존 창 위치·크기 설정을 유지한다. 자체 모달 입력 상태만 소유하며 창 닫기·세션 초기화·종료 시 정리한다. |
| 설계도 아이콘 | `HomesteadIconRenderer`가 기존 캐시와 복제된 시각 모델을 사용한다. 요청당 임시 카메라·렌더 텍스처를 정리하고 전역 렌더 상태를 복원한다. 대기열은 프레임당 하나씩 처리하고 데디케이트에서는 실행하지 않는다. |
| 게임 API | 새 PieceTable HashSet/카테고리 목록, InventoryElement, SimulationDistance/Vector2s, TerrainComp.Save/Poke, Inventory.Changed 및 VisEquipment.AttachItem 시그니처를 반영했다. 변경된 private 접근은 `HomesteadGameAccess` 등의 캐시된 Harmony 접근자를 사용한다. |
| 패치 대상 | Inventory.Load 및 ItemData.GetTooltip의 정확한 오버로드를 명시했다. 기존 Harmony 우선순위와 상태 전달은 유지하고 자체 프리팹·탭 등록은 마지막 우선순위를 사용한다. |
| 제작자 | Piece.SetCreator의 새 플랫폼 ID 인자를 채운다. 원격 요청은 준비된 peer와 player ID를 대조하고 인증된 socket의 플랫폼 ID를 사용하며, 해석 실패는 생성 전에 거부한다. |
| 설정 동기화 | 별도 원인인 ServerSync 오류는 고정된 `valheim-1.0.7-r1` DLL로 대응했다. 기존 병합 방식을 유지한다. 출처·해시는 `Libs/ServerSync.md`에 기록했다. |

기존 설정 키, 블루프린트/YAML 및 상점 저장 형식, 공개 연동 표면, 커스텀 ZDO/RPC 키, 구매·지급·재료 에스크로 정책은 변경하지 않았다. 선택적 모드 연동 코드는 유지했다. 다른 모드의 비등록 프리팹을 Jotunn 전역 캐시에서 찾던 간접 경로는 이제 ObjectDB/ZNetScene에 등록된 프리팹을 기준으로 하므로 해당 조합은 별도 확인이 필요하다.

## 구조 교체와 구분되는 내용물 보호 수정

1.0.7에서는 컨테이너 내용물이 byte[]이고 진열대 부착물이 정수 해시다. 이전 읽기 방식은 미로드 상자·진열대를 빈 것으로 볼 수 있었다. Area Dismantle은 새 형식을 읽고, 버전 109의 정확한 빈 인벤토리 payload만 빈 것으로 인정한다. 손상·잘림·알 수 없는 버전·지원하지 않는 문자열 데이터는 철거 대상으로 허용하지 않는다. 실물 인벤토리, 소유권, 거리, 권한 및 중복 처리 보호를 제거하지 않았다.

## 컴파일 참조와 접근 제한

`environment.props`의 원본 게임 DLL이 입력이다. 기존 프로젝트의 다수 비공개 접근을 일괄 재작성하지 않기 위해 `GameReferences.targets`는 **BepInEx.AssemblyPublicizer.MSBuild 0.4.2**로 `obj` 아래에만 컴파일용 사본을 만든다. 분석은 보존된 원본에서 수행했다. 게임 폴더의 과거 `publicized_assemblies`는 빌드 입력에서 제외했다.

컴파일용 사본의 public 표시를 원본 API로 간주하지 않는다. 도구의 Mono unsafe 모듈 처리와 생성된 접근 검사 특성을 최종 병합 DLL에 포함하며, 접근 제한을 바꾸지 않은 실제 Mono 게임에서 검사했다. 원본 게임 DLL을 덮어쓰거나 배포하지 않는다. 이 구성의 검증 명령은 `dotnet build`이며 다른 MSBuild 호스트와 Linux 런타임은 미검증이다.

## 검증과 재현

### 빌드 및 자동 검사

```powershell
dotnet build Homestead.csproj -c Debug -p:DeployToGame=true
./tests/Run-RegressionChecks.ps1
```

Debug 빌드 및 ILRepack 병합 성공, 경고/오류 0개. 최종 DLL/manifest의 Jotunn 의존성 부재, 480개 listing ID, 깊은 복제 독립성, 샘플 블루프린트 네 개의 직렬화 왕복, 원자적 파일 저장 보호, 내장 번역/설계도 리소스, circlet 입력/정리 순서 검사를 통과했다. `DeployToGame=true`는 최종 `Homestead.dll`만 plugins에 복사한다.

### 실제 Unity/게임 실행 검사

```powershell
dotnet build tests/RuntimeProbe/RuntimeProbe.csproj -c Debug
./tests/Start-RuntimeProbe.ps1 -Role server
./tests/Start-RuntimeProbe.ps1 -Role client
```

실행 스크립트는 프로세스를 시작하고 즉시 반환한다. 각 `artifacts/runtime-<role>/probe.txt`의 `COMPLETE` 또는 `FAIL`, 프로세스 종료 및 BepInEx 로그를 함께 확인한다. 테스트 플러그인은 일반 게임 폴더에서는 실행하지 않으며, 빌드·패키징에 포함되지 않는다. 게임 데이터/Mono는 설치 폴더의 junction으로 읽고 실행 파일·플러그인·설정·로그·테스트 월드/캐릭터는 artifacts에 격리한다. 이 폴더를 정리할 때 junction의 원본 대상을 재귀 삭제해서는 안 된다.

클라이언트는 서버용 `-savedir` 인자를 처리하지 않으므로 테스트 플러그인의 Awake에서 공개 `Utils.SetSaveDataPath`를 호출하고 경로를 검사한다. 초기 검사에서 일반 저장 폴더에 생성했던 `homestead_probe` 캐릭터와 `HomesteadProbe` 월드/캐시는 `artifacts/initial-probe-saves`로 옮겼다. 기존 사용자 캐릭터·월드는 이동하지 않았다. 경로 수정 후 클라이언트와 서버 검사를 다시 통과했다.

클라이언트의 격리 로컬 호스트 및 데디케이트 프로세스에서 **Jotunn 없이** 로딩, Harmony 패치 설치, 번역 등록, 상자 템플릿/ZDO 생성, 미로드 상자·진열대 내용물 보호를 검사했다. 클라이언트에서는 건축 목록과 탭, 수리 버튼, 기본 휠 스프라이트, 설계도 아이콘 렌더, 상점 창/로컬 목록 응답, 입력 차단 해제를 검사했다. 숨김 batchmode의 검은 화면 캡처 대신 실제 UI Canvas를 임시 카메라로 렌더한 이미지를 사용했다. 화면 재현은 일반 플레이 조작과 구분한다.

### 아직 필요한 검증

- 서로 다른 클라이언트의 호스트/데디케이트 접속, Steam/PlayFab 교차 플레이, 접속 중단·재접속 및 설정 권한/잠금 동기화.
- 실제 다중 사용자 구매·지급·설계도 재료 투입·철거 중 소유권 이전, 재전송, 인벤토리 가득 참 및 서버 저장/재시작 시 소실·복제 방지.
- 선택적 모드와 다른 건축 카테고리 등록 모드의 동시 사용, 여러 ServerSync 내장 모드의 패치 합성.
- 일반 플레이에서 다양한 해상도·UI 배율·한글·게임패드, 모달 중첩/드래그, 실제 지형 저장/복원, circlet 원격 표시.
- 대형 설계도의 프레임 시간·GC 측정. 자체 기능의 리소스 검색은 HUD 초기화 시, UI 생성은 기존 지연 생성 시점, 리플렉션 탐색은 접근자 초기화 시에 한정했지만 정량 성능 개선 수치는 측정하지 않았다.

이 실행 검사는 두 프로세스 간 실제 접속이나 전체 게임 기능 검증을 의미하지 않는다.
