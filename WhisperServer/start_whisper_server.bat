@echo off
rem Starts the local Whisper speech-to-text server used by WhisperSpeechInput (Unity starts it on its own when needed).
rem Models: small.en (default, fastest), medium.en, large-v3-turbo. Close this window to stop the server.
cd /d "%~dp0"
py whisper_server.py --model small.en --port 8970
pause
