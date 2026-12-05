@echo off
rem Brick visual-QA gate. Builds the production renderer as a host harness, renders every theme x
rem page x edge-case to native PNGs, asserts layout invariants from real glyph ink, writes a contact
rem sheet, and exits non-zero on any failure. See .claude/skills/brick-visual-qa.
powershell -NoProfile -ExecutionPolicy Bypass -File "%~dp0pcmon\tools\visual-qa.ps1" %*
exit /b %errorlevel%
