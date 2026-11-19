@echo off
cd /d "%~dp0"
py -3 "%~dp0QuestionnaireTools\serve_questionnaire.py" %*
if errorlevel 1 pause
