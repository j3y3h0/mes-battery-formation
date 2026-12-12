# CREDITS — 사용한 오픈소스

> 개인 프로젝트 / 가상 공장. 아래는 이 저장소가 빌드·테스트에 사용하는 외부 구성요소와 라이선스입니다(버전은 `Directory.Packages.props`, `src/web/package.json` 기준).
> 외부 코드를 복사해 넣은 것은 없으며, 모두 패키지 관리자로 참조합니다.

## 백엔드 (.NET 8)

| 구성요소 | 용도 | 라이선스 |
|---|---|---|
| .NET 8 SDK / ASP.NET Core / Entity Framework Core 8 (Microsoft.*) | 런타임·웹·ORM | MIT |
| Microsoft.Data.Sqlite / SQLitePCLRaw / SQLite | 테스트·로컬 DB | MIT / Apache-2.0 / Public Domain |
| Microsoft.EntityFrameworkCore.SqlServer / Microsoft.Data.SqlClient | MSSQL | MIT |
| Swashbuckle.AspNetCore | OpenAPI | MIT |
| Serilog, Serilog.AspNetCore, Serilog.Sinks.Console, Serilog.Formatting.Compact | 구조화 로그 | Apache-2.0 |
| BenchmarkDotNet | 성능 측정 | MIT |
| xUnit, xunit.runner.visualstudio, Microsoft.NET.Test.Sdk | 테스트 | Apache-2.0 / MIT |
| coverlet.collector | 커버리지 | MIT |
| **OPCFoundation.NetStandard.Opc.Ua.Server / .Client** | OPC UA 서버·클라이언트(21단계) | MIT (패키지 메타데이터) |
| **OPCFoundation.NetStandard.Opc.Ua.Core** 외 의존 패키지 | OPC UA 스택 | **OPC Foundation 비회원 GPL-2.0 / 회원 RCL** — `Mes.Equipment.OpcUa` 에만 격리(아키텍처 테스트로 강제). 배포 시 검토 필요 |
| Newtonsoft.Json (OPC UA 의존) | JSON | MIT |
| **Google.OrTools** (+ 플랫폼별 `Google.OrTools.runtime.*` 네이티브) | APS 배정 최적화 CP-SAT 솔버(TODO B-2) — `Mes.Aps` 에만 격리(아키텍처 테스트로 강제) | Apache-2.0 |
| Google.Protobuf (OR-Tools 의존) | 솔버 모델 직렬화 | BSD-3-Clause |
| **ModelContextProtocol.Core** 2.4.1 | MES 조회용 MCP 서버(TODO B-3, `Mes.Mcp` 에만). 공식 C# MCP SDK | Apache-2.0 |
| Microsoft.Extensions.AI.Abstractions · System.Net.ServerSentEvents (MCP SDK 의존) | 도구 함수 메타데이터·전송 | MIT |

## 웹 (src/web, npm)

| 구성요소 | 용도 | 라이선스 |
|---|---|---|
| Next.js / React / React DOM | 웹 화면 | MIT |
| @microsoft/signalr | 실시간 갱신 클라이언트 | MIT |
| three (three.js) — `OrbitControls` 포함 | 디지털 트윈 3D(TODO B-5) | MIT |
| TypeScript, ESLint(eslint-config-next), Vitest, Testing Library, jsdom, @vitejs/plugin-react, @types/* | 빌드·검사·단위 테스트 | Apache-2.0 / MIT |
| Playwright | 웹 E2E·화면 캡처 | Apache-2.0 |

## 데모 컨테이너 기반 이미지(34단계, 저장소에 포함하지 않고 실행 시 내려받음)

| 이미지 | 용도 | 라이선스 |
|---|---|---|
| mcr.microsoft.com/dotnet/sdk:8.0 | `Dockerfile.demo` 빌드·실행 | MIT(.NET), 기반 OS 패키지는 각 배포판 라이선스 |
| node:22-bookworm-slim (Docker 공식 이미지) | compose `web` 서비스 | Node.js MIT, 기반 OS 패키지는 Debian 라이선스 |

## CI(37단계, 저장소에는 워크플로 정의만)
| 구성요소 | 용도 | 라이선스 |
|---|---|---|
| actions/checkout, actions/setup-dotnet, actions/setup-node, actions/upload-artifact (GitHub 공식) | 워크플로 단계 | MIT |
| mcr.microsoft.com/mssql/server:2022-latest | CI MSSQL 통합 테스트(실행 시 내려받음) | Microsoft SQL Server Developer/Express 사용 조건(EULA 동의 환경변수) |
| actionlint (rhysd/actionlint) | 워크플로 문법 확인 — 로컬에서만 실행, 저장소에 포함 안 함 | MIT |

## 1페이지 요약 PDF(TODO A-4, 저장소에는 산출물만)
| 구성요소 | 용도 | 라이선스 |
|---|---|---|
| Pandoc(시스템 설치, 저장소에 포함 안 함) | `scripts/one-pager.sh`: 마크다운 → HTML | GPL-2.0+ (도구로만 실행, 산출물은 이 프로젝트 문서) |
| Playwright Chromium(웹 E2E 와 같은 것) | HTML → A4 PDF | Apache-2.0 / Chromium BSD |

## 데모 영상(TODO A-2, 저장소에는 산출물만)
| 구성요소 | 용도 | 라이선스 |
|---|---|---|
| Playwright(이미 웹 E2E 에 사용) | `recordVideo` 로 webm 녹화 | Apache-2.0 |
| FFmpeg(시스템 설치, 저장소에 포함 안 함) | webm → GIF 변환(`scripts/demo-video.sh`) | LGPL-2.1+ / GPL(빌드 구성에 따라). 산출 GIF·webm 은 이 프로젝트 화면 녹화물 |

## 직접 구현한 것(라이브러리 미사용)
- Prometheus 텍스트 노출 형식 포매터(32단계): `src/backend/Mes.Api/Observability/PrometheusText.cs`
- Modbus TCP 프레임·서버·클라이언트(FC03/06/16): `src/backend/Mes.Equipment.Protocols/Modbus`
- SPC 관리도 상수·Western Electric 규칙, OEE 계산, 시드 난수(Box–Muller): `src/backend/Mes.Domain`
- 공정능력 지수·Anderson-Darling 정규성·정규 CDF(erfc Chebyshev 근사)·히스토그램(TODO B-1): `src/backend/Mes.Domain/Quality/Capability.cs`. ARL 몬테카를로 실험: `src/backend/Mes.BusinessCase/Simulation/SpcArlExperiment.cs`

## 참고 자료(코드 복사 없음)
- Modbus Application Protocol Specification V1.1b3 (Modbus Organization) — 프레임 구조
- OPC UA 명세 개요(OPC Foundation) — 노드·세션 개념
- ISA-95, ISA-18.2, MESA-11 — 용어·구조 참고(문서 요약은 직접 작성)
- 관리도 상수(A2·D3·D4)는 통계 교재에 널리 실린 표준 값
- NIST/SEMATECH e-Handbook of Statistical Methods 6.1.6(공정능력 예제)·1.3.5.14(Anderson-Darling 식·임계값) — 식과 테스트 기대값(미국 정부 저작물)
- SciPy `scipy.stats.anderson`(BSD-3-Clause) — 저장소 밖에서 한 번 실행해 A² 기대값을 얻는 데만 사용, 저장소에 포함·참조 안 함
- Numerical Recipes 의 erfc Chebyshev 근사 계수(공개 문헌의 수치 상수, 코드 복사 아님)
- Champ & Woodall(1987), Western Electric 규칙 1~4 ARL0 91.75 — ARL 실험 검증 기대값
