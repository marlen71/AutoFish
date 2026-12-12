@echo off
cd /d "%~dp0"
py -3 blackjack_advisor.py
if errorlevel 1 (
  echo Could not start the assistant. Install Python 3.10 or newer with Tkinter.
  pause
)
