delivery\KFTCTaxCAP_Setup_1.0.0.exe(2026-12-04 11:24 빌드)용 PDB 후보 — 미검증(Phase 59 P59-4b, 2026-12-04)
설치 파일 안 exe를 꺼내 대조하지 못했다: innoextract 1.9가 이 Inno Setup 형식(로더 revision 2)을 읽지 못함.
후보: 직전 커밋 76ccaec(11:23)를 make_installer와 같은 조건으로 결정적 빌드(-p:KftcDistribution=true -p:KftcUpdateDisabled=false, PathMap→C:\Project\KFTCTaxCAP\, SDK 9.0.201).
  76ccaec\       — 빌드 때 src 미커밋 변경이 없었다면
  76ccaec-dirty\ — 있었다면(InformationalVersion 1.0.0+76ccaec-dirty)
쓰는 법: 1.0.0 설치본 덤프를 열 때 두 폴더를 모두 기호 경로에 넣는다. 디버거는 exe의 PDB 식별자(GUID)가 맞는 것만 쓰고, 맞지 않으면 무시한다.
덤프의 KFTCTaxCAP.exe 버전 문자열(1.0.0+커밋)로 어느 쪽인지도 알 수 있다.

SHA-256:
0419ba3e29199351ebb0cf32f6cacb1074d86b7bb42f21a07927cb172ddc51c2  76ccaec\KFTCTaxCAP.exe
75ea91737d61e58d2f3fbc7094012bdc97ffc811516222811d3095014f9d50e6  76ccaec\KFTCTaxCAP.pdb
43d636ef3d693ba1555a6bbc32a19cbe58db7e5db9253f398f69f1d0020e4b40  76ccaec\KFTCTaxCAP.Updater.exe
a3504b17231e18df3e8480584c20092226f72ef11957c1189fd64afe50170308  76ccaec-dirty\KFTCTaxCAP.exe
4219dca38e5af9f0347d5b080017cde07ecb582215e3452e0d63cec3548435d2  76ccaec-dirty\KFTCTaxCAP.pdb
d6a49287cacfc9393dd4145bf7d657aba1bd47de3df70cf536da32ed561d2a1a  76ccaec-dirty\KFTCTaxCAP.Updater.exe
