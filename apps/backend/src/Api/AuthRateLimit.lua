local count = redis.call('INCR', KEYS[1])
if count == 1 then redis.call('EXPIRE', KEYS[1], 60) end
if count > 30 then return redis.call('TTL', KEYS[1]) + 1 end

count = redis.call('INCR', KEYS[2])
if count == 1 then redis.call('EXPIRE', KEYS[2], 60) end
if count > 5 then return redis.call('TTL', KEYS[2]) + 1 end

return 0
