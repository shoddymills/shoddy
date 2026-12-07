   10 REM cap-mode: MODE errors. Last: a MODE clears the screen.
   20 ON ERROR PRINT ;ERR;" ";:REPORT:PRINT:GOTO 60
   30 DIM Z 10000
   40 MODE 0
   50 PRINT "MODE 0 was allowed with 10000 bytes dimmed"
   60 ON ERROR PRINT ;ERR;" ";:REPORT:PRINT:END
   70 MODE 8
   80 PRINT "MODE 8 was allowed"
